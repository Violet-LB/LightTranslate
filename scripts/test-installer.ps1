[CmdletBinding()]
param(
    [string]$InstallerPath
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$artifactsRoot = [System.IO.Path]::GetFullPath(
    (Join-Path $projectRoot 'artifacts'))
$validationDirectory = [System.IO.Path]::GetFullPath(
    (Join-Path $artifactsRoot 'install-validation'))
$allowedPrefix = $artifactsRoot.TrimEnd('\') + '\'
$runKeyPath = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$startupValueName = 'LightTranslate'
$applicationProcess = $null
$uninstallerPath = Join-Path $validationDirectory 'unins000.exe'

if ([string]::IsNullOrWhiteSpace($InstallerPath)) {
    # 取最近生成的安装包，避免把版本号硬编码在这里而与 csproj 脱节。
    $installerDirectory = Join-Path $artifactsRoot 'installer'
    $candidate = Get-ChildItem -LiteralPath $installerDirectory `
        -Filter 'LightTranslate-Setup-*-x64.exe' `
        -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if ($null -eq $candidate) {
        throw "No installer was found in $installerDirectory. Run scripts\build-release.ps1 first."
    }

    $InstallerPath = $candidate.FullName
    Write-Host "Testing installer: $InstallerPath"
}

$InstallerPath = [System.IO.Path]::GetFullPath($InstallerPath)
if (-not (Test-Path -LiteralPath $InstallerPath)) {
    throw "Installer was not found: $InstallerPath"
}

if (-not $validationDirectory.StartsWith(
    $allowedPrefix,
    [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "Validation directory is outside artifacts: $validationDirectory"
}

$existingInstallation = Get-ChildItem -LiteralPath `
    'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall' `
    -ErrorAction SilentlyContinue |
    Get-ItemProperty |
    Where-Object {
        $_.DisplayName -eq '轻译' -or
        $_.PSChildName -like '*5D33E40B-7873-4A27-AF0A-FF1BD5130F51*'
    } |
    Select-Object -First 1

if ($null -ne $existingInstallation) {
    throw 'A per-user installation of 轻译 already exists. Refusing to replace it during validation.'
}

$startupBefore = (
    Get-ItemProperty -LiteralPath $runKeyPath `
        -Name $startupValueName -ErrorAction SilentlyContinue
).$startupValueName
$startupExisted = $null -ne $startupBefore

if (Test-Path -LiteralPath $validationDirectory) {
    Remove-Item -LiteralPath $validationDirectory -Recurse -Force
}

try {
    $installArguments = @(
        '/VERYSILENT',
        '/SUPPRESSMSGBOXES',
        '/NORESTART',
        '/NOICONS',
        "/DIR=`"$validationDirectory`""
    )
    $installerProcess = Start-Process -FilePath $InstallerPath `
        -ArgumentList $installArguments -Wait -PassThru
    if ($installerProcess.ExitCode -ne 0) {
        throw "Installer exited with code $($installerProcess.ExitCode)."
    }

    $applicationPath = Join-Path $validationDirectory 'LightTranslate.exe'
    $tesseractModel = Join-Path $validationDirectory `
        'tessdata\eng.traineddata'
    foreach ($requiredFile in @($applicationPath, $tesseractModel)) {
        if (-not (Test-Path -LiteralPath $requiredFile)) {
            throw "Installed file is missing: $requiredFile"
        }
    }

    $applicationProcess = Start-Process -FilePath $applicationPath `
        -ArgumentList '--background' -PassThru
    Start-Sleep -Seconds 3
    if ($applicationProcess.HasExited) {
        throw "Installed application exited unexpectedly with code $($applicationProcess.ExitCode)."
    }

    Stop-Process -Id $applicationProcess.Id -Force
    $applicationProcess.WaitForExit(5000) | Out-Null
    $applicationProcess = $null

    if (-not (Test-Path -LiteralPath $uninstallerPath)) {
        throw "Uninstaller was not found: $uninstallerPath"
    }

    $uninstallerProcess = Start-Process -FilePath $uninstallerPath `
        -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') `
        -Wait -PassThru
    if ($uninstallerProcess.ExitCode -ne 0) {
        throw "Uninstaller exited with code $($uninstallerProcess.ExitCode)."
    }

    for ($attempt = 0;
         $attempt -lt 40 -and
         (Test-Path -LiteralPath $validationDirectory);
         $attempt++) {
        Start-Sleep -Milliseconds 250
    }

    if (Test-Path -LiteralPath $validationDirectory) {
        throw "Uninstaller did not remove the installation directory: $validationDirectory"
    }

    $startupAfter = (
        Get-ItemProperty -LiteralPath $runKeyPath `
            -Name $startupValueName -ErrorAction SilentlyContinue
    ).$startupValueName
    if ($null -ne $startupAfter) {
        throw 'Uninstaller did not remove the LightTranslate startup entry.'
    }

    Write-Host 'Installer validation passed: install, launch, and uninstall.'
}
finally {
    if ($null -ne $applicationProcess -and
        -not $applicationProcess.HasExited) {
        Stop-Process -Id $applicationProcess.Id -Force `
            -ErrorAction SilentlyContinue
    }

    if (Test-Path -LiteralPath $uninstallerPath) {
        Start-Process -FilePath $uninstallerPath `
            -ArgumentList @(
                '/VERYSILENT',
                '/SUPPRESSMSGBOXES',
                '/NORESTART'
            ) `
            -Wait -ErrorAction SilentlyContinue | Out-Null
    }

    if (Test-Path -LiteralPath $validationDirectory) {
        Remove-Item -LiteralPath $validationDirectory -Recurse -Force
    }

    if ($startupExisted) {
        New-Item -Path $runKeyPath -Force | Out-Null
        Set-ItemProperty -LiteralPath $runKeyPath `
            -Name $startupValueName -Value $startupBefore
    }
    else {
        Remove-ItemProperty -LiteralPath $runKeyPath `
            -Name $startupValueName -ErrorAction SilentlyContinue
    }
}
