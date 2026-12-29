[CmdletBinding()]
param(
    [string]$Version = '7.0.2'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$toolsRoot = Join-Path $projectRoot '.tools'
$downloadsDirectory = Join-Path $toolsRoot 'downloads'
$installDirectory = Join-Path $toolsRoot 'InnoSetup7'
$installerName = "innosetup-$Version-x64.exe"
$installerPath = Join-Path $downloadsDirectory $installerName
$downloadUrl = "https://github.com/jrsoftware/issrc/releases/download/is-$($Version.Replace('.', '_'))/$installerName"

New-Item -ItemType Directory -Force -Path $downloadsDirectory | Out-Null

if (-not (Test-Path -LiteralPath $installerPath)) {
    Write-Host "Downloading official Inno Setup $Version..."
    Invoke-WebRequest -UseBasicParsing -Uri $downloadUrl -OutFile $installerPath
}

$signature = Get-AuthenticodeSignature -LiteralPath $installerPath
if ($signature.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
    throw "Inno Setup installer signature is not valid: $($signature.Status)"
}

$signerSubject = $signature.SignerCertificate.Subject
if ($signerSubject -notmatch 'Pyrsys B\.V\.') {
    throw "Unexpected Inno Setup signer: $signerSubject"
}

$installerHash = Get-FileHash -Algorithm SHA256 -LiteralPath $installerPath
Write-Host "Verified signer: $signerSubject"
Write-Host "Installer SHA-256: $($installerHash.Hash)"

$arguments = @(
    '/PORTABLE=1',
    '/VERYSILENT',
    '/SUPPRESSMSGBOXES',
    '/NORESTART',
    '/CURRENTUSER',
    "/DIR=`"$installDirectory`""
)

$process = Start-Process -FilePath $installerPath -ArgumentList $arguments -Wait -PassThru
if ($process.ExitCode -ne 0) {
    throw "Inno Setup portable installation failed with exit code $($process.ExitCode)."
}

$compilerPath = Join-Path $installDirectory 'ISCC.exe'
if (-not (Test-Path -LiteralPath $compilerPath)) {
    throw "Inno Setup compiler was not found at $compilerPath."
}

Write-Host "Inno Setup compiler is ready: $compilerPath"
