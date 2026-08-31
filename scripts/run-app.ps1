[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$DiagnosticsPath
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
$application = Join-Path $projectRoot "src\LightTranslate.App\bin\$Configuration\net8.0-windows10.0.17763.0\LightTranslate.dll"

if (-not (Test-Path -LiteralPath $application)) {
    throw 'LightTranslate build not found. Run scripts\build.ps1 first.'
}

if (-not [string]::IsNullOrWhiteSpace($DiagnosticsPath)) {
    $env:LIGHTTRANSLATE_DIAGNOSTICS_PATH = $DiagnosticsPath
}

if (Test-Path -LiteralPath $localDotnet) {
    & $localDotnet $application
}
else {
    & dotnet $application
}

exit $LASTEXITCODE
