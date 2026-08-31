[CmdletBinding()]
param(
    [string]$KeepInstallerPath
)

$ErrorActionPreference = 'Stop'
$projectRoot = [System.IO.Path]::GetFullPath(
    (Split-Path -Parent $PSScriptRoot))
$projectPrefix = $projectRoot.TrimEnd('\') + '\'
$script:FreedBytes = [long]0
$removedPaths = [System.Collections.Generic.List[string]]::new()

function Assert-ProjectChildPath {
    param([Parameter(Mandatory)][string]$Path)

    $resolved = [System.IO.Path]::GetFullPath($Path)
    if (-not $resolved.StartsWith(
            $projectPrefix,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean a path outside the project: $resolved"
    }

    return $resolved
}

function Get-PathBytes {
    param([Parameter(Mandatory)][string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        return [long]0
    }

    $item = Get-Item -LiteralPath $Path -Force
    if (-not $item.PSIsContainer) {
        return [long]$item.Length
    }

    $sum = (
        Get-ChildItem -LiteralPath $Path `
            -File `
            -Recurse `
            -Force `
            -ErrorAction SilentlyContinue |
        Measure-Object -Property Length -Sum
    ).Sum
    if ($null -eq $sum) {
        return [long]0
    }

    return [long]$sum
}

function Remove-ProjectDirectory {
    param([Parameter(Mandatory)][string]$Path)

    $resolved = Assert-ProjectChildPath -Path $Path
    if (-not (Test-Path -LiteralPath $resolved)) {
        return
    }

    $script:FreedBytes += Get-PathBytes -Path $resolved
    Remove-Item -LiteralPath $resolved -Recurse -Force
    $removedPaths.Add($resolved)
}

function Remove-ProjectFile {
    param([Parameter(Mandatory)][string]$Path)

    $resolved = Assert-ProjectChildPath -Path $Path
    if (-not (Test-Path -LiteralPath $resolved)) {
        return
    }

    $script:FreedBytes += Get-PathBytes -Path $resolved
    Remove-Item -LiteralPath $resolved -Force
    $removedPaths.Add($resolved)
}

function Remove-TempFile {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$TempRoot
    )

    $resolved = [System.IO.Path]::GetFullPath($Path)
    $tempPrefix = $TempRoot.TrimEnd('\') + '\'
    if (-not $resolved.StartsWith(
            $tempPrefix,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to clean a path outside the temp directory: $resolved"
    }

    if (-not (Test-Path -LiteralPath $resolved)) {
        return
    }

    $script:FreedBytes += Get-PathBytes -Path $resolved
    Remove-Item -LiteralPath $resolved -Force
    $removedPaths.Add($resolved)
}

$generatedRoots = @(
    (Join-Path $projectRoot 'src'),
    (Join-Path $projectRoot 'tests')
)
foreach ($generatedRoot in $generatedRoots) {
    if (-not (Test-Path -LiteralPath $generatedRoot)) {
        continue
    }

    $generatedDirectories = @(
        Get-ChildItem -LiteralPath $generatedRoot `
            -Directory `
            -Recurse `
            -Force |
        Where-Object { $_.Name -in @('bin', 'obj') } |
        Sort-Object { $_.FullName.Length } -Descending
    )
    foreach ($directory in $generatedDirectories) {
        Remove-ProjectDirectory -Path $directory.FullName
    }
}

$artifactsRoot = Join-Path $projectRoot 'artifacts'
if (Test-Path -LiteralPath $artifactsRoot) {
    $generatedArtifactDirectories = @(
        Get-ChildItem -LiteralPath $artifactsRoot -Directory -Force |
        Where-Object {
            $_.Name -eq 'publish' -or
            $_.Name -like 'publish-*'
        }
    )
    foreach ($directory in $generatedArtifactDirectories) {
        Remove-ProjectDirectory -Path $directory.FullName
    }
}

foreach ($relativePath in @(
        'TestResults',
        'tmp',
        '.cli-home',
        '.tools\downloads'
    )) {
    Remove-ProjectDirectory -Path (
        Join-Path $projectRoot $relativePath)
}

$installerRoot = Join-Path $artifactsRoot 'installer'
if (Test-Path -LiteralPath $installerRoot) {
    $installerRootFull = [System.IO.Path]::GetFullPath($installerRoot)
    if ([string]::IsNullOrWhiteSpace($KeepInstallerPath)) {
        $latestInstaller = Get-ChildItem -LiteralPath $installerRoot `
            -File `
            -Filter 'LightTranslate-Setup-*-x64.exe' |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
        if ($null -ne $latestInstaller) {
            $KeepInstallerPath = $latestInstaller.FullName
        }
    }

    $keepFiles = [System.Collections.Generic.HashSet[string]]::new(
        [System.StringComparer]::OrdinalIgnoreCase)
    if (-not [string]::IsNullOrWhiteSpace($KeepInstallerPath)) {
        $keepInstallerFull = [System.IO.Path]::GetFullPath(
            $KeepInstallerPath)
        $installerPrefix = $installerRootFull.TrimEnd('\') + '\'
        if (-not $keepInstallerFull.StartsWith(
                $installerPrefix,
                [System.StringComparison]::OrdinalIgnoreCase)) {
            throw "Installer to keep is outside artifacts\installer: $keepInstallerFull"
        }

        $null = $keepFiles.Add($keepInstallerFull)
        $null = $keepFiles.Add("$keepInstallerFull.sha256")
    }

    foreach ($file in Get-ChildItem -LiteralPath $installerRoot -File -Force) {
        if (-not $keepFiles.Contains($file.FullName)) {
            Remove-ProjectFile -Path $file.FullName
        }
    }
}

$tempRoot = [System.IO.Path]::GetFullPath(
    [System.IO.Path]::GetTempPath())
$tempFiles = @(
    Get-ChildItem -LiteralPath $tempRoot -File -Force `
        -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Name -eq 'lighttranslate-dotnet-install.ps1' -or
        $_.Name -like 'lighttranslate-vocabulary-*.json'
    }
)
foreach ($file in $tempFiles) {
    Remove-TempFile -Path $file.FullName -TempRoot $tempRoot
}

$freedMB = [math]::Round($script:FreedBytes / 1MB, 2)
Write-Host ''
Write-Host "Iteration cleanup complete. Freed approximately $freedMB MB."
Write-Host "Removed paths: $($removedPaths.Count)"
Write-Host 'Preserved: source, .dotnet, .nuget, .tools\InnoSetup7, and the latest installer.'

