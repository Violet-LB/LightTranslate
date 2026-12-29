[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source }
$application = Join-Path $projectRoot `
    'src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.dll'
$surfaceScript = Join-Path $PSScriptRoot 'show-ocr-test-surface.ps1'
$diagnostics = Join-Path $projectRoot `
    'artifacts\ocr-overlay-regression.jsonl'
$surfaceErrorLog = Join-Path $projectRoot `
    'artifacts\ocr-test-surface-error.log'
$surfaceTitle = 'LightTranslate OCR Blank Test Surface'
$applicationProcess = $null
$surfaceProcess = $null

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class LightTranslateOcrTestNative
{
    public const uint MouseLeftDown = 0x0002;
    public const uint MouseLeftUp = 0x0004;
    public const byte VkF8 = 0x77;
    public const uint KeyUp = 0x0002;
    public delegate bool EnumWindowsCallback(
        IntPtr window,
        IntPtr parameter);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindow(
        string className,
        string windowName);

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(
        IntPtr window,
        out uint processId);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(
        IntPtr window,
        out Rect rectangle);

    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    public static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    public static extern void mouse_event(
        uint flags,
        uint dx,
        uint dy,
        uint data,
        UIntPtr extraInfo);

    [DllImport("user32.dll")]
    public static extern void keybd_event(
        byte virtualKey,
        byte scanCode,
        uint flags,
        UIntPtr extraInfo);

    public static IntPtr FindVisibleWindowForProcess(int processId)
    {
        IntPtr found = IntPtr.Zero;
        long largestArea = 0;
        EnumWindows(
            delegate(IntPtr window, IntPtr parameter)
            {
                uint ownerProcessId;
                GetWindowThreadProcessId(window, out ownerProcessId);
                if (ownerProcessId == (uint)processId &&
                    IsWindowVisible(window))
                {
                    Rect rectangle;
                    if (GetWindowRect(window, out rectangle))
                    {
                        long area =
                            (long)(rectangle.Right - rectangle.Left) *
                            (rectangle.Bottom - rectangle.Top);
                        if (area > largestArea)
                        {
                            largestArea = area;
                            found = window;
                        }
                    }
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }
}
'@

function Wait-ForWindow {
    param(
        [Parameter(Mandatory)][string]$Title,
        [int]$TimeoutMilliseconds = 5000
    )

    $deadline = [DateTime]::UtcNow.AddMilliseconds(
        $TimeoutMilliseconds)
    do {
        $window = [LightTranslateOcrTestNative]::FindWindow(
            $null,
            $Title)
        if ($window -ne [IntPtr]::Zero) {
            return $window
        }

        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Window did not appear: $Title"
}

function Wait-ForProcessWindow {
    param(
        [Parameter(Mandatory)][int]$ProcessId,
        [int]$TimeoutMilliseconds = 5000
    )

    $deadline = [DateTime]::UtcNow.AddMilliseconds(
        $TimeoutMilliseconds)
    do {
        $window =
            [LightTranslateOcrTestNative]::FindVisibleWindowForProcess(
                $ProcessId)
        if ($window -ne [IntPtr]::Zero) {
            return $window
        }

        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Visible window did not appear for process $ProcessId."
}

function Send-OcrHotkey {
    [LightTranslateOcrTestNative]::keybd_event(
        [LightTranslateOcrTestNative]::VkF8,
        0,
        0,
        [UIntPtr]::Zero)
    [LightTranslateOcrTestNative]::keybd_event(
        [LightTranslateOcrTestNative]::VkF8,
        0,
        [LightTranslateOcrTestNative]::KeyUp,
        [UIntPtr]::Zero)
}

function Wait-ForDiagnostic {
    param(
        [Parameter(Mandatory)][string]$Pattern,
        [int]$TimeoutMilliseconds = 10000
    )

    $deadline = [DateTime]::UtcNow.AddMilliseconds(
        $TimeoutMilliseconds)
    do {
        $content = Get-Content -Raw -LiteralPath $diagnostics `
            -ErrorAction SilentlyContinue
        if ($content -match $Pattern) {
            return
        }

        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Diagnostic event did not appear: $Pattern"
}

if (Get-Process -Name 'LightTranslate' -ErrorAction SilentlyContinue) {
    throw 'Close the installed LightTranslate process before OCR validation.'
}

if (Test-Path -LiteralPath $diagnostics) {
    Remove-Item -LiteralPath $diagnostics -Force
}
if (Test-Path -LiteralPath $surfaceErrorLog) {
    Remove-Item -LiteralPath $surfaceErrorLog -Force
}

[LightTranslateOcrTestNative+Point]$originalCursor =
    [LightTranslateOcrTestNative+Point]::new()
if (-not [LightTranslateOcrTestNative]::GetCursorPos(
        [ref]$originalCursor)) {
    throw 'Unable to read the current cursor position.'
}

try {
    $surfaceProcess = Start-Process -FilePath 'powershell.exe' `
        -ArgumentList @(
            '-Sta',
            '-NoProfile',
            '-ExecutionPolicy',
            'Bypass',
            '-File',
            "`"$surfaceScript`""
        ) `
        -RedirectStandardError $surfaceErrorLog `
        -PassThru
    try {
        $surfaceWindow = Wait-ForProcessWindow `
            -ProcessId $surfaceProcess.Id
    }
    catch {
        $surfaceProcess.Refresh()
        $surfaceError = Get-Content -Raw `
            -LiteralPath $surfaceErrorLog `
            -ErrorAction SilentlyContinue
        throw "OCR test surface failed. Exit=$($surfaceProcess.ExitCode); Error=$surfaceError"
    }
    [LightTranslateOcrTestNative+Rect]$surfaceRect =
        [LightTranslateOcrTestNative+Rect]::new()
    if (-not [LightTranslateOcrTestNative]::GetWindowRect(
            $surfaceWindow,
            [ref]$surfaceRect)) {
        throw 'Unable to read the OCR test surface bounds.'
    }

    $env:LIGHTTRANSLATE_DIAGNOSTICS_PATH = $diagnostics
    $applicationProcess = Start-Process -FilePath $dotnet `
        -ArgumentList @("`"$application`"", '--background') `
        -WindowStyle Hidden `
        -PassThru
    Start-Sleep -Seconds 3
    if ($applicationProcess.HasExited) {
        throw "LightTranslate exited with code $($applicationProcess.ExitCode)."
    }

    $null = [LightTranslateOcrTestNative]::SetForegroundWindow(
        $surfaceWindow)
    Send-OcrHotkey
    $null = Wait-ForProcessWindow `
        -ProcessId $applicationProcess.Id `
        -TimeoutMilliseconds 5000

    $startX = $surfaceRect.Left + 120
    $startY = $surfaceRect.Top + 120
    $endX = $surfaceRect.Right - 120
    $endY = $surfaceRect.Bottom - 120
    $null = [LightTranslateOcrTestNative]::SetCursorPos(
        $startX,
        $startY)
    [LightTranslateOcrTestNative]::mouse_event(
        [LightTranslateOcrTestNative]::MouseLeftDown,
        0,
        0,
        0,
        [UIntPtr]::Zero)
    for ($step = 1; $step -le 12; $step++) {
        $x = [int]($startX + (($endX - $startX) * $step / 12))
        $y = [int]($startY + (($endY - $startY) * $step / 12))
        $null = [LightTranslateOcrTestNative]::SetCursorPos($x, $y)
        Start-Sleep -Milliseconds 25
    }

    [LightTranslateOcrTestNative]::mouse_event(
        [LightTranslateOcrTestNative]::MouseLeftUp,
        0,
        0,
        0,
        [UIntPtr]::Zero)

    Wait-ForDiagnostic -Pattern '"eventName":"ocr_region_selected"'
    Wait-ForDiagnostic -Pattern '"eventName":"ocr_failed"'
    $diagnosticContent = Get-Content -Raw -LiteralPath $diagnostics
    if ($diagnosticContent -match '"eventName":"ocr_region_cancelled"') {
        throw 'OCR region was cancelled after mouse release.'
    }

    Write-Host 'OCR overlay validation passed.'
}
finally {
    $null = [LightTranslateOcrTestNative]::SetCursorPos(
        $originalCursor.X,
        $originalCursor.Y)

    if ($null -ne $applicationProcess -and
        -not $applicationProcess.HasExited) {
        Stop-Process -Id $applicationProcess.Id -Force `
            -ErrorAction SilentlyContinue
    }

    if ($null -ne $surfaceProcess -and
        -not $surfaceProcess.HasExited) {
        Stop-Process -Id $surfaceProcess.Id -Force `
            -ErrorAction SilentlyContinue
    }
}
