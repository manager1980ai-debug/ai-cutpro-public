#requires -Version 5.1
param(
    [Parameter(Mandatory)][string]$Archive,
    [Parameter(Mandatory)][string]$Commit,
    [Parameter(Mandatory)][string]$Destination,
    [Parameter(Mandatory)][string]$ReferenceExe
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$installer = Join-Path $PSScriptRoot '../packaging/Install-AICutProPreview.ps1'
$digest = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
$referenceHash = (Get-FileHash -LiteralPath $ReferenceExe -Algorithm SHA256).Hash
$badHash = '0' * 64
$badCommit = '0' * 40
if ($Commit -eq $badCommit) { $badCommit = '1' * 40 }

function Expect-Rejection([scriptblock]$Action, [string]$Message) {
    $rejected = $false
    try { & $Action | Out-Null }
    catch {
        if ($_.Exception.Message -notlike "*$Message*") { throw }
        $rejected = $true
    }
    if (!$rejected) { throw "Expected installer refusal: $Message." }
}

Expect-Rejection { & $installer -Archive $Archive -ExpectedSha256 $badHash -ExpectedCommit $Commit -Destination $Destination } 'SHA-256'
Expect-Rejection { & $installer -Archive $Archive -ExpectedSha256 $digest -ExpectedCommit $badCommit -Destination $Destination } 'revision'
if (Test-Path -LiteralPath $Destination) { throw 'Refusal created the destination.' }

& $installer -Archive $Archive -ExpectedSha256 $digest -ExpectedCommit $Commit -Destination $Destination | Out-Null
$installedExe = Join-Path $Destination 'AICutPro.App.exe'
$manifest = Get-Content -LiteralPath (Join-Path $Destination 'preview-manifest.json') -Raw | ConvertFrom-Json
$expectedCount = if ($manifest.schema -eq 2) { 7 } else { 3 }
if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -cne $referenceHash -or
    @(Get-ChildItem -LiteralPath $Destination -Force -File -Recurse).Count -ne $expectedCount) {
    throw 'Installed directory does not match the packaged candidate.'
}
Expect-Rejection { & $installer -Archive $Archive -ExpectedSha256 $digest -ExpectedCommit $Commit -Destination $Destination } 'new installation directory'
if ((Get-FileHash -LiteralPath $installedExe -Algorithm SHA256).Hash -cne $referenceHash -or
    (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -cne $digest) {
    throw 'The verified installation or its source changed.'
}

if ($env:OS -eq 'Windows_NT') {
    $tagged = "$Destination-internet.zip"
    $taggedTarget = "$Destination-tagged"
    Copy-Item -LiteralPath $Archive -Destination $tagged
    $mark = "[ZoneTransfer]`r`nZoneId=3`r`n"
    Set-Content -LiteralPath $tagged -Stream Zone.Identifier -Value $mark -NoNewline
    & $installer -Archive $tagged -ExpectedSha256 $digest -ExpectedCommit $Commit -Destination $taggedTarget | Out-Null
    $copiedMark = Get-Content -LiteralPath (Join-Path $taggedTarget 'AICutPro.App.exe') -Stream Zone.Identifier -Raw
    if ($copiedMark -cne $mark) { throw 'The installed EXE lost its Internet-origin mark.' }
    if ($manifest.schema -eq 2) {
        $ocrMark = Get-Content -LiteralPath (Join-Path $taggedTarget 'ocr/tesseract.exe') -Stream Zone.Identifier -Raw
        if ($ocrMark -cne $mark) { throw 'The portable OCR lost its Internet-origin mark.' }
    }
    Write-Output 'Windows preview Internet-origin mark PASS: preserved without launching the tagged file'
}
Write-Output 'Windows preview local installation PASS: exact files, wrong digest and revision refused, no overwrite'
