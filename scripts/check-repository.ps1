[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location $root
try {
    $tracked = @(git -c core.quotepath=false ls-files)
    if ($LASTEXITCODE -or $tracked.Count -eq 0) { throw 'Run in a Git checkout.' }
    $blocked = '(^|/)(bin|obj|artifacts|\.artifacts|\.nuget|\.cli-home|\.tools|\.research|Studies|\.vs|\.idea|external-tests)/|(^|/)(\.env(?!\.example$)($|\.)|settings\.json|credentials\.dat|vocabulary\.json)|\.(pfx|p12|pem|key|snk|exe|dll|nupkg|zip|qyread|log|jsonl|data|index|sqlite|dmp)$'
    $package = 'src/LightTranslate.App/LightTranslate.App.csproj'
    $version = ([xml](Get-Content $package -Raw -Encoding UTF8)).Project.PropertyGroup.VersionPrefix
    [xml]$manifest = Get-Content 'src/LightTranslate.App/app.manifest' -Raw -Encoding UTF8
    if ($manifest.assembly.assemblyIdentity.version -ne "$version.0") { throw 'Manifest version mismatch.' }

    foreach ($file in $tracked) {
        if ($file -match $blocked) { throw "Unexpected private or generated file $file" }
        $full = Join-Path $root $file
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "Missing tracked file $file" }
        $folder = Split-Path -Parent $full
        if ($file -like '*.ps1') {
            $tokens = $null
            $errors = $null
            [void][System.Management.Automation.Language.Parser]::ParseFile($full,[ref]$tokens,[ref]$errors)
            if ($errors.Count) { throw "$file $($errors[0].Message)" }
        }
        if ($file -match '\.(csproj|xaml|props|pubxml|manifest)$|^NuGet\.Config$') {
            [xml]$xml = Get-Content -LiteralPath $full -Encoding UTF8 -Raw
            if ($file -like '*.csproj') {
                if (-not (Test-Path -LiteralPath (Join-Path $folder 'packages.lock.json'))) { throw "Missing lock for $file" }
                foreach ($node in $xml.SelectNodes('//*[@Include]')) {
                    $path = $node.GetAttribute('Include')
                    if ($node.Name -in @('Compile','Content','Resource','ProjectReference') -and
                        $path -notmatch '\$\(' -and -not (Test-Path -Path (Join-Path $folder $path))) {
                        throw "Bad project reference in $file ($path)"
                    }
                }
            }
        }
        if ($file -like '*.md') {
            $md = Get-Content -LiteralPath $full -Encoding UTF8 -Raw
            foreach ($link in [regex]::Matches($md,'\]\(([^)\s]+)\)')) {
                $path = $link.Groups[1].Value.Split('#')[0]
                if (-not $path -or $path -match '^(https?:|mailto:)') { continue }
                $path = [uri]::UnescapeDataString($path)
                if (-not (Test-Path -LiteralPath (Join-Path $folder $path))) { throw "Missing link in $file ($path)" }
            }
        }
        if ($file -match '\.(md|ps1|cs|xaml|yml|json|config|iss|py|csproj|props|txt)$') {
            $content = Get-Content -LiteralPath $full -Encoding UTF8 -Raw
            if ($content -match '(?i)[a-z]:[\\/]+users[\\/]+[^/\\\s]+[\\/]|/(?:home|Users)/[^\s/]+/|gh[pousr]_[A-Za-z0-9]{25,}|github_pat_[A-Za-z0-9_]{34,}|-----BEGIN (?:RSA |OPENSSH |EC )?PRIVATE KEY-----\s+[a-zA-Z0-9+/]{30,}') {
                throw "Review a possible credential or home path in $file. Values suppressed."
            }
        }
    }
    foreach ($file in @('global.json','src/LightTranslate.Infrastructure/Documents/BabelDocPackages.json','scripts/format-baseline.json')) {
        [void](Get-Content -LiteralPath $file -Raw -Encoding UTF8 | ConvertFrom-Json)
    }
    Write-Host "Repository checks passed ($($tracked.Count) tracked files, v$version)."
}
finally { Pop-Location }
