[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
$dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }
$nugetConfig = Join-Path $projectRoot 'NuGet.Config'

$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget\packages'
$env:APPDATA = Join-Path $projectRoot '.cli-home\AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $projectRoot '.cli-home\AppData\Local'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

Push-Location $projectRoot
try {
    & $dotnetCommand restore 'LightTranslate.sln' `
        --configfile $nugetConfig `
        '-p:NuGetAudit=false'
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnetCommand build 'LightTranslate.sln' --configuration $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnetCommand test 'LightTranslate.sln' --configuration $Configuration --no-build --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}
