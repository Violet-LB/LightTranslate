[CmdletBinding()]
param([switch]$Strict)

# Compare existing whitespace debt by file. Never modify the source tree.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tool = Join-Path $root '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $tool)) { $tool = 'dotnet' }
$report = Join-Path $root ('artifacts\format\' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $report -Force | Out-Null
$baseline = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'format-baseline.json') -Encoding UTF8 -Raw | ConvertFrom-Json
Push-Location $root
try {
    $ErrorActionPreference = 'Continue'
    & $tool format whitespace LightTranslate.sln --verify-no-changes --no-restore --report $report *> (Join-Path $report 'format.log')
    $result = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($result -eq 0) { Write-Host 'No whitespace violations.'; exit 0 }
    $json = Join-Path $report 'format-report.json'
    if ($result -ne 2 -or -not (Test-Path -LiteralPath $json)) { throw "Formatter failed. See $report" }
    $rows = Get-Content -LiteralPath $json -Encoding UTF8 -Raw | ConvertFrom-Json
    $total = 0
    $excess = 0
    foreach ($row in $rows) {
        $name = $row.FilePath.Substring($root.Length + 1).Replace('\','/')
        $current = $row.FileChanges.Count
        $total += $current
        $allowed = if ($Strict) { 0 } else { [int]$baseline.$name }
        if ($current -gt $allowed) {
            Write-Host "$name $current (allowed $allowed)"
            $excess += $current - $allowed
        }
    }
    if ($total -eq 0) { throw "No diagnostics found for exit code 2. See $report" }
    Write-Host "Whitespace diagnostics $total in $($rows.Count) files. Over baseline $excess. See $report"
    if ($excess -gt 0) { exit 2 }
    # Do not leak dotnet format exit code 2 to callers that check LASTEXITCODE.
    exit 0
}
finally { Pop-Location }
