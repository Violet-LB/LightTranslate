[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Release',
    [string]$PackageSource
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
$dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }

$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget\packages'
$env:APPDATA = Join-Path $projectRoot '.cli-home\AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $projectRoot '.cli-home\AppData\Local'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TEMP = Join-Path $env:DOTNET_CLI_HOME 'Temp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null

$restoreArgs = @('--configfile', (Join-Path $projectRoot 'NuGet.Config'), '--locked-mode', '-p:NuGetAudit=false')
if ($PackageSource) { $restoreArgs += @('--source', $PackageSource) }

Push-Location $projectRoot
try {
    & $dotnetCommand restore 'LightTranslate.sln' @restoreArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $dotnetCommand build 'LightTranslate.sln' --configuration $Configuration --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    $testArgs = @()
    if ($env:GITHUB_ACTIONS -eq 'true') {
        # Keep the short streaming-timeout tests independent of unrelated test collections on hosted runners.
        $testArgs = @('-m:1', '--', 'xUnit.ParallelizeTestCollections=false')
    }
    & $dotnetCommand test 'LightTranslate.sln' --configuration $Configuration --no-build --no-restore @testArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    Pop-Location
}
