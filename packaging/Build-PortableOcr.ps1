#requires -Version 7
param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$env:VCPKG_PIN = 'f986b05c3624773d2af153059733ef0e3c01c91b'
$modelPin = '65727574dfcd264acbb0c3e07860e4e9e9b22185'
$modelBase = "https://raw.githubusercontent.com/tesseract-ocr/tessdata_fast/$modelPin"
$modelHash = '7d4322bd2a7749724879683fc3912cb542f19906c83bcc1a52132556427170b2'
$pkg = Join-Path $env:RUNNER_TEMP 'aicutpro-vcpkg'
git init $pkg
git -C $pkg fetch --depth 1 https://github.com/microsoft/vcpkg.git $env:VCPKG_PIN
if ($LASTEXITCODE) { throw 'vcpkg fetch failed' }
git -C $pkg checkout --detach FETCH_HEAD
if ((git -C $pkg rev-parse HEAD).Trim() -ne $env:VCPKG_PIN) { throw 'Unexpected vcpkg commit' }
& (Join-Path $pkg 'bootstrap-vcpkg.bat') -disableMetrics
if ($LASTEXITCODE) { throw 'vcpkg bootstrap failed' }
Push-Location $pkg
try {
  & .\vcpkg.exe install 'tesseract[core]' 'leptonica[core]' --triplet x64-windows-static --binarysource=clear
  if ($LASTEXITCODE) { throw 'Static OCR build failed' }
  & .\vcpkg.exe list
} finally {
  Pop-Location
}

$target = Join-Path $pkg 'installed/x64-windows-static'
$models = New-Item -ItemType Directory -Path (Join-Path $OutputDirectory 'tessdata') -Force
$exe = Join-Path $OutputDirectory 'tesseract.exe'
$eng = Join-Path $models.FullName 'eng.traineddata'
Copy-Item -LiteralPath (Join-Path $target 'tools/tesseract/tesseract.exe') -Destination $exe
Invoke-WebRequest "$modelBase/eng.traineddata" -OutFile $eng
if ((Get-FileHash -Algorithm SHA256 $eng).Hash -ne $modelHash) { throw 'Unexpected OCR model' }
$version = (& $exe --version | Out-String)
if ($LASTEXITCODE -or $version -match 'libcurl|libarchive' -or $version -notmatch 'tesseract 5\.5\.5') {
    throw "Unexpected OCR capabilities: $version"
}
$licenses = @('giflib', 'leptonica', 'libjpeg-turbo', 'liblzma', 'libpng',
    'libwebp', 'openjpeg', 'tesseract', 'tiff', 'zlib')
Push-Location $pkg
try {
    $packages = @(& .\vcpkg.exe list | Where-Object { $_ -match ':x64-windows-static\s' })
    if ($LASTEXITCODE) { throw 'Could not enumerate static OCR packages' }
} finally { Pop-Location }
$inventory = [ordered]@{}
$enabled = @()
foreach ($line in ($packages | Sort-Object)) {
    if ($line -match '^(?<name>[a-z0-9-]+)\[(?<feature>[a-z0-9-]+)\]:x64-windows-static\s') {
        $enabled += "$($Matches.name)[$($Matches.feature)]"
        continue
    }
    if ($line -notmatch '^(?<name>[a-z0-9-]+):x64-windows-static\s+(?<version>\S+)') {
        throw "Unexpected vcpkg package entry: $line"
    }
    $inventory[$Matches.name] = $Matches.version
}
if ($enabled -match '^tesseract\[') { throw 'Unexpected optional Tesseract feature in portable OCR' }
if (Compare-Object $licenses @($inventory.Keys)) { throw 'Review licensing for the changed static dependency inventory' }
$notices = @('AI CutPro portable OCR: third-party license and copyright notices.')
foreach ($name in $licenses) {
    $copyright = Join-Path $target "share/$name/copyright"
    if (!(Test-Path -LiteralPath $copyright -PathType Leaf)) { throw "License missing: $name" }
    $notices += "`n===== $name $($inventory[$name]) =====`n" + (Get-Content -LiteralPath $copyright -Raw)
}
$notices += "`n===== tessdata_fast English model =====`n" + (Invoke-RestMethod "$modelBase/LICENSE")
$notices -join "`n" | Set-Content -Encoding utf8 -LiteralPath (Join-Path $OutputDirectory 'NOTICE.txt')
[ordered]@{
    vcpkg_source = "https://github.com/microsoft/vcpkg/tree/$env:VCPKG_PIN"
    target = 'x64-windows-static'
    requested_features = @('tesseract[core]', 'leptonica[core]')
    packages = $inventory
    enabled_features = $enabled
    engine_version = $version.Trim()
    exe_sha256 = (Get-FileHash -Algorithm SHA256 $exe).Hash.ToLowerInvariant()
    model_source = "$modelBase/eng.traineddata"
    model_sha256 = $modelHash
    workflow_run = $env:GITHUB_RUN_ID
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 -LiteralPath (Join-Path $OutputDirectory 'provenance.json')
