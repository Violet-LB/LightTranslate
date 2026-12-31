[CmdletBinding()]
param(
    # 省略时从 LightTranslate.App.csproj 的 VersionPrefix 读取，该文件是版本号唯一真源。
    [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')]
    [string]$Version,

    [ValidateNotNullOrEmpty()]
    [string]$Publisher = 'LightTranslate',

    [string]$InnoCompilerPath,
    [switch]$PreserveArtifacts
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$localDotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
$dotnetCommand = if (Test-Path -LiteralPath $localDotnet) { $localDotnet } else { 'dotnet' }
$nugetConfig = Join-Path $projectRoot 'NuGet.Config'
$solutionPath = Join-Path $projectRoot 'LightTranslate.sln'
$appProject = Join-Path $projectRoot 'src\LightTranslate.App\LightTranslate.App.csproj'
$publishDirectory = Join-Path $projectRoot 'artifacts\publish\win-x64'
$installerDirectory = Join-Path $projectRoot 'artifacts\installer'
$installerScript = Join-Path $projectRoot 'packaging\LightTranslate.iss'
$cleanupScript = Join-Path $projectRoot 'scripts\cleanup-iteration.ps1'
$artifactsRoot = [System.IO.Path]::GetFullPath((Join-Path $projectRoot 'artifacts'))

function Read-ProjectVersion {
    param([Parameter(Mandatory)][string]$ProjectPath)

    [xml]$project = Get-Content -LiteralPath $ProjectPath -Raw -Encoding UTF8
    $prefix = @($project.Project.PropertyGroup.VersionPrefix) |
        Where-Object { -not [string]::IsNullOrWhiteSpace($_) } |
        Select-Object -First 1
    if ([string]::IsNullOrWhiteSpace($prefix)) {
        throw "VersionPrefix was not found in $ProjectPath."
    }

    return $prefix.Trim()
}

function Read-ManifestVersion {
    param([Parameter(Mandatory)][string]$ManifestPath)

    [xml]$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8
    $identity = $manifest.SelectSingleNode(
        "/*[local-name()='assembly']/*[local-name()='assemblyIdentity']")
    if ($null -eq $identity -or
        [string]::IsNullOrWhiteSpace($identity.version)) {
        throw "assemblyIdentity version was not found in $ManifestPath."
    }

    return $identity.version.Trim()
}

$projectVersion = Read-ProjectVersion -ProjectPath $appProject
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $projectVersion
}
elseif ($Version -ne $projectVersion) {
    throw "Requested version $Version does not match VersionPrefix $projectVersion in LightTranslate.App.csproj. Update the project file instead of passing -Version."
}

# app.manifest carries a hand-maintained copy of the version. It is not
# generated from the project file, so it would silently go stale again.
$manifestPath = Join-Path $projectRoot 'src\LightTranslate.App\app.manifest'
$manifestVersion = Read-ManifestVersion -ManifestPath $manifestPath
if ($manifestVersion -notlike "$Version.*") {
    throw "app.manifest assemblyIdentity version is $manifestVersion but VersionPrefix is $Version. Update app.manifest to $Version.0."
}

if ($PreserveArtifacts) {
    $installerDirectory = Join-Path $artifactsRoot "LightTranslate-$Version"
    if (Test-Path -LiteralPath $installerDirectory) {
        $installerDirectory += '-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
    }
    $publishDirectory = Join-Path $installerDirectory 'app'
}
$expectedInstallerName = "LightTranslate-Setup-$Version-x64.exe"
$expectedInstallerPath = Join-Path $installerDirectory $expectedInstallerName

if ([string]::IsNullOrWhiteSpace($InnoCompilerPath)) {
    $InnoCompilerPath = Join-Path $projectRoot '.tools\InnoSetup7\ISCC.exe'
}

if ($Publisher.IndexOfAny([char[]]@('"', "`r", "`n")) -ge 0) {
    throw 'Publisher cannot contain quotation marks or line breaks.'
}

function Remove-ArtifactDirectory {
    param([Parameter(Mandatory)][string]$Path)

    $resolvedTarget = [System.IO.Path]::GetFullPath($Path)
    $allowedPrefix = $artifactsRoot.TrimEnd('\') + '\'
    if (-not $resolvedTarget.StartsWith(
        $allowedPrefix,
        [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to delete a path outside the artifacts directory: $resolvedTarget"
    }

    if (Test-Path -LiteralPath $resolvedTarget) {
        Remove-Item -LiteralPath $resolvedTarget -Recurse -Force
    }
}

function Invoke-CheckedCommand {
    param(
        [Parameter(Mandatory)][string]$Command,
        [Parameter(Mandatory)][string[]]$Arguments
    )

    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code $LASTEXITCODE`: $Command"
    }
}

if (-not (Test-Path -LiteralPath $InnoCompilerPath)) {
    throw "Inno Setup compiler was not found. Run scripts\bootstrap-inno-setup.ps1 first, or pass -InnoCompilerPath."
}

$env:DOTNET_CLI_HOME = Join-Path $projectRoot '.cli-home'
$env:NUGET_PACKAGES = Join-Path $projectRoot '.nuget\packages'
$env:APPDATA = Join-Path $projectRoot '.cli-home\AppData\Roaming'
$env:LOCALAPPDATA = Join-Path $projectRoot '.cli-home\AppData\Local'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:TEMP = Join-Path $env:DOTNET_CLI_HOME 'Temp'
$env:TMP = $env:TEMP
New-Item -ItemType Directory -Force -Path $env:TEMP | Out-Null

Push-Location $projectRoot
try {
    if (-not $PreserveArtifacts) {
        Remove-ArtifactDirectory -Path $publishDirectory
        Remove-ArtifactDirectory -Path $installerDirectory
    }

    Invoke-CheckedCommand -Command $dotnetCommand -Arguments @(
        'restore',
        $solutionPath,
        '--locked-mode',
        '--configfile',
        $nugetConfig,
        '-p:NuGetAudit=false',
        "-p:Version=$Version"
    )

    Invoke-CheckedCommand -Command $dotnetCommand -Arguments @(
        'build',
        $solutionPath,
        '--configuration',
        'Release',
        '--no-restore',
        "-p:Version=$Version"
    )

    Invoke-CheckedCommand -Command $dotnetCommand -Arguments @(
        'test',
        $solutionPath,
        '--configuration',
        'Release',
        '--no-build',
        '--no-restore',
        "-p:Version=$Version",
        '-m:1',
        '--',
        'xUnit.ParallelizeTestCollections=false'
    )

    Invoke-CheckedCommand -Command $dotnetCommand -Arguments @(
        'restore',
        $appProject,
        '--runtime',
        'win-x64',
        # Keep RID-specific runtime resolution separate from the portable development locks.
        '-p:NuGetLockFilePath=obj\publish.packages.lock.json',
        '--configfile',
        $nugetConfig,
        '-p:NuGetAudit=false',
        "-p:Version=$Version"
    )

    Invoke-CheckedCommand -Command $dotnetCommand -Arguments @(
        'publish',
        $appProject,
        '--configuration',
        'Release',
        '--runtime',
        'win-x64',
        '--self-contained',
        'true',
        '--no-restore',
        '--output',
        $publishDirectory,
        '-p:PublishProfile=win-x64',
        "-p:Version=$Version",
        "-p:Company=$Publisher",
        "-p:Authors=$Publisher",
        '-p:DebugType=None',
        '-p:DebugSymbols=false'
    )

    $publishedExecutable = Join-Path $publishDirectory 'LightTranslate.exe'
    $tesseractModel = Join-Path $publishDirectory 'tessdata\eng.traineddata'
    $thirdPartyNotices = Join-Path $publishDirectory 'THIRD_PARTY_NOTICES.md'
    $readingSample = Join-Path $publishDirectory 'examples\Recall-example.pdf'
    $methodSample = Join-Path $publishDirectory 'examples\Method-example.pdf'
    $marginSample = Join-Path $publishDirectory 'examples\Margins-example.pdf'
    foreach ($requiredFile in @($publishedExecutable, $tesseractModel, $thirdPartyNotices, $readingSample, $methodSample, $marginSample)) {
        if (-not (Test-Path -LiteralPath $requiredFile)) {
            throw "Required published file is missing: $requiredFile"
        }
    }

    New-Item -ItemType Directory -Force -Path $installerDirectory | Out-Null
    Invoke-CheckedCommand -Command $InnoCompilerPath -Arguments @(
        "/DAppVersion=$Version",
        "/DPublisher=$Publisher",
        "/DPublishDir=$publishDirectory",
        "/O$installerDirectory",
        $installerScript
    )

    if (-not (Test-Path -LiteralPath $expectedInstallerPath)) {
        throw "Expected installer was not generated: $expectedInstallerPath"
    }

    $hash = Get-FileHash -Algorithm SHA256 -LiteralPath $expectedInstallerPath
    $hashPath = Join-Path $installerDirectory "$expectedInstallerName.sha256"
    $hashLine = "$($hash.Hash.ToLowerInvariant())  $expectedInstallerName"
    Set-Content -LiteralPath $hashPath -Value $hashLine -Encoding Ascii

    if (-not $PreserveArtifacts) {
        & $cleanupScript -KeepInstallerPath $expectedInstallerPath
    } else {
        $launcher = Join-Path $installerDirectory 'Read-Offline.cmd'
        Set-Content -LiteralPath $launcher -Encoding Ascii -Value @(
            '@echo off',
            'setlocal DisableDelayedExpansion',
            'start "" /D "%~dp0app" "%~dp0app\LightTranslate.exe" --offline --example'
        )
        $guide = Join-Path $projectRoot 'docs\reading-workspace.md'
        Set-Content -LiteralPath (Join-Path $installerDirectory 'Read-Notes.cmd') -Encoding Ascii -Value @(
            '@echo off',
            'setlocal DisableDelayedExpansion',
            'start "" /D "%~dp0app" "%~dp0app\LightTranslate.exe" --offline --annotate "%~dp0app\examples\Recall-example.pdf"'
        )
        Set-Content -LiteralPath (Join-Path $installerDirectory 'Try-Margins.cmd') -Encoding Ascii -Value @(
            '@echo off',
            'setlocal DisableDelayedExpansion',
            'if "%~1"=="" goto example',
            'start "" /D "%~dp0app" "%~dp0app\LightTranslate.exe" --offline --margins "%~f1"',
            'exit /b',
            ':example',
            'start "" /D "%~dp0app" "%~dp0app\LightTranslate.exe" --offline --margin-example'
        )
        if (Test-Path -LiteralPath $guide) {
            Copy-Item -LiteralPath $guide -Destination (Join-Path $installerDirectory 'Reading.md')
            $images = Join-Path $installerDirectory 'images'
            New-Item -ItemType Directory -Force -Path $images | Out-Null
            Get-ChildItem -LiteralPath (Join-Path $projectRoot 'docs\images') -Filter 'study-*.png' |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $images }
            Get-ChildItem -LiteralPath (Join-Path $projectRoot 'docs\images') -Filter 'margin-*.png' |
                ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $images }
        }
    }

    Write-Host ''
    Write-Host 'Release package created successfully.'
    Write-Host "Installer: $expectedInstallerPath"
    Write-Host "SHA-256:  $($hash.Hash)"
    Write-Host "Hash file: $hashPath"
}
finally {
    Pop-Location
}
