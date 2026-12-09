#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{64}\z')][string]$ExpectedSha256,
    [Parameter(Mandatory)][ValidatePattern('\A[0-9a-fA-F]{40}\z')][string]$ExpectedCommit,
    [string]$Destination
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression

$commit = $ExpectedCommit.ToLowerInvariant()
$exeName = 'AICutPro.App.exe'
$guideName = 'WINDOWS_PREVIEW_START_RU.md'
$manifestName = 'preview-manifest.json'
$limits = [System.Collections.Generic.Dictionary[string,long]]::new([StringComparer]::Ordinal)
$limits.Add($exeName, 150000000)
$limits.Add($guideName, 65536)
$limits.Add($manifestName, 16384)
$ocrExe = 'ocr/tesseract.exe'
$limits.Add($ocrExe, 30000000)
$limits.Add('ocr/tessdata/eng.traineddata', 10000000)
$limits.Add('ocr/NOTICE.txt', 1000000)
$limits.Add('ocr/provenance.json', 65536)

function Copy-ExactEntry($Entry, [IO.Stream]$Output) {
    $source = $Entry.Open()
    try {
        $buffer = New-Object byte[] 65536
        $total = 0L
        while (($count = $source.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $total += $count
            if ($total -gt $Entry.Length) { throw 'ZIP member expanded beyond its declared length.' }
            $Output.Write($buffer, 0, $count)
        }
        if ($total -ne $Entry.Length) { throw 'ZIP member length mismatch.' }
    } finally { $source.Dispose() }
}

function Confirm-Amd64Image([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($stream.Length -lt 64 -or $reader.ReadUInt16() -ne 0x5A4D) {
            throw 'Windows PE header missing.'
        }
        $stream.Position = 60
        $offset = $reader.ReadUInt32()
        if ($offset -lt 64 -or $offset -gt $stream.Length - 26) { throw 'Invalid Windows PE header.' }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x00004550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'Expected an AMD64 PE image.'
        }
        $stream.Position = $offset + 24
        if ($reader.ReadUInt16() -ne 0x020B) { throw 'Expected a PE32+ image.' }
    } finally { $stream.Dispose() }
}

if ([string]::IsNullOrWhiteSpace($Destination)) {
    $local = [Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    if ([string]::IsNullOrWhiteSpace($local)) { throw 'Local application data directory is unavailable.' }
    $Destination = Join-Path (Join-Path $local 'AI CutPro/Preview') $commit
}
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
$parent = [IO.Path]::GetDirectoryName($target)
if ([string]::IsNullOrWhiteSpace($parent) -or (Test-Path -LiteralPath $target)) {
    throw 'Choose a new installation directory. Existing files and directories are never replaced.'
}

$archivePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Archive)
$package = [IO.File]::Open($archivePath, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
$staging = $null
try {
    if ($package.Length -le 0 -or $package.Length -gt 192000000) { throw 'Preview ZIP size is invalid.' }
    if ((Get-FileHash -Algorithm SHA256 -InputStream $package).Hash -ine $ExpectedSha256) {
        throw 'Preview ZIP SHA-256 does not match the trusted digest.'
    }
    $package.Position = 0
    $zip = [IO.Compression.ZipArchive]::new($package, [IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        $entries = [System.Collections.Generic.Dictionary[string,IO.Compression.ZipArchiveEntry]]::new([StringComparer]::Ordinal)
        foreach ($entry in $zip.Entries) {
            if (!$limits.ContainsKey($entry.FullName) -or $entries.ContainsKey($entry.FullName) -or
                $entry.Length -le 0 -or $entry.Length -gt $limits[$entry.FullName]) {
                throw 'Unexpected, duplicated or oversized preview ZIP member.'
            }
            $entries.Add($entry.FullName, $entry)
        }
        $bundledOcr = $entries.Count -eq $limits.Count
        if ($entries.Count -ne 3 -and !$bundledOcr) { throw 'The preview ZIP is incomplete.' }
        $payload = @($exeName, $guideName)
        if ($bundledOcr) {
            $payload += @($ocrExe, 'ocr/tessdata/eng.traineddata', 'ocr/NOTICE.txt', 'ocr/provenance.json')
        }
        foreach ($name in ($payload + $manifestName)) {
            if (!$entries.ContainsKey($name)) { throw 'The preview ZIP is incomplete.' }
        }
        $schema = if ($bundledOcr) { 2 } else { 1 }

        $manifestBytes = [IO.MemoryStream]::new()
        try {
            Copy-ExactEntry $entries[$manifestName] $manifestBytes
            $strictUtf8 = [Text.UTF8Encoding]::new($false, $true)
            $manifest = $strictUtf8.GetString($manifestBytes.ToArray()) | ConvertFrom-Json
        } finally { $manifestBytes.Dispose() }

        if ($manifest.schema -cne $schema -or $manifest.candidate -cne $commit -or
            $manifest.runtime -cne 'win-x64' -or
            $manifest.self_contained -isnot [bool] -or !$manifest.self_contained -or
            $manifest.scope -cne 'Windows x64 portable preview; no machine control; no manual acceptance' -or
            @($manifest.files.PSObject.Properties).Count -ne $payload.Count) {
            throw 'Unexpected preview revision, runtime or scope.'
        }
        foreach ($name in $payload) {
            $meta = $manifest.files.PSObject.Properties[$name].Value
            if ($meta.bytes -ne $entries[$name].Length -or $meta.sha256 -cnotmatch '\A[0-9a-f]{64}\z') {
                throw "Invalid manifest for $name."
            }
        }

        [IO.Directory]::CreateDirectory($parent) | Out-Null
        $work = Join-Path $parent ('.aicutpro-preview-' + [Guid]::NewGuid().ToString('N'))
        New-Item -ItemType Directory -Path $work -ErrorAction Stop | Out-Null
        $staging = $work
        foreach ($name in ($payload + $manifestName)) {
            $file = Join-Path $staging $name
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file)) | Out-Null
            $output = [IO.File]::Open($file, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try {
                Copy-ExactEntry $entries[$name] $output
                $output.Flush($true)
            } finally { $output.Dispose() }
            if ($name -ne $manifestName -and
                (Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash -ine $manifest.files.PSObject.Properties[$name].Value.sha256) {
                throw "Preview file SHA-256 mismatch: $name."
            }
        }
        Confirm-Amd64Image (Join-Path $staging $exeName)
        if ($bundledOcr) { Confirm-Amd64Image (Join-Path $staging $ocrExe) }
        # Do not strip the Internet-origin mark from a downloaded package.
        if ($env:OS -eq 'Windows_NT' -and
            (Get-Item -LiteralPath $archivePath -Stream *).Stream -contains 'Zone.Identifier') {
            $zone = Get-Content -LiteralPath $archivePath -Stream Zone.Identifier -Raw
            Set-Content -LiteralPath (Join-Path $staging $exeName) -Stream Zone.Identifier -Value $zone -NoNewline
            if ($bundledOcr) {
                Set-Content -LiteralPath (Join-Path $staging $ocrExe) -Stream Zone.Identifier -Value $zone -NoNewline
            }
        }
        [IO.Directory]::Move($staging, $target)
        $staging = $null
    } finally { $zip.Dispose() }
} finally {
    $package.Dispose()
    if ($null -ne $staging -and [IO.Directory]::Exists($staging)) {
        [IO.Directory]::Delete($staging, $true)
    }
}
Write-Output $target
