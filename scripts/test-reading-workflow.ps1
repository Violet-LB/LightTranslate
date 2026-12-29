[CmdletBinding()]
param([switch]$Preview, [string]$PackageSource)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
$dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }
$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget\packages'
$env:APPDATA = Join-Path $projectRoot '.cli-home\AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $projectRoot '.cli-home\AppData\Local'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TEMP = Join-Path $env:DOTNET_CLI_HOME 'Temp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null
$restoreArgs = @('--configfile', (Join-Path $projectRoot 'NuGet.Config'), '--locked-mode', '-p:NuGetAudit=false')
if ($PackageSource) { $restoreArgs += @('--source', $PackageSource) }

Push-Location $projectRoot
try {
    $project = 'tests\LightTranslate.App.SmokeTests\LightTranslate.App.SmokeTests.csproj'
    & $dotnetCommand restore $project @restoreArgs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & $dotnetCommand build $project -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $runArguments = @('run', '--project', $project, '-c', 'Release', '--no-build', '--no-restore', '--')
    if ($Preview) { $runArguments += '--preview' }
    & $dotnetCommand @runArguments
    exit $LASTEXITCODE
}
finally { Pop-Location }
