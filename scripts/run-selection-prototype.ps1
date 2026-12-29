[CmdletBinding()]
param(
    [string]$DiagnosticsPath
)

$ErrorActionPreference = 'Stop'
$runner = Join-Path $PSScriptRoot 'run-app.ps1'
& $runner -Configuration Release -DiagnosticsPath $DiagnosticsPath
exit $LASTEXITCODE
