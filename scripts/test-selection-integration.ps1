[CmdletBinding()]
param(
    [string]$CaptureCardPath
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source }
$application = Join-Path $projectRoot `
    'src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.dll'
$testDocument = Join-Path $projectRoot `
    'artifacts\selection-integration.txt'
$diagnostics = Join-Path $projectRoot `
    'artifacts\selection-integration.jsonl'
$applicationProcess = $null
$notepadProcess = $null
$notepadWindow = [IntPtr]::Zero

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class LightTranslateSelectionTestNative
{
    public const uint MouseLeftDown = 0x0002;
    public const uint MouseLeftUp = 0x0004;
    public const uint MouseMove = 0x0001;
    public const uint SwpShowWindow = 0x0040;
    public static readonly IntPtr HwndTopmost = new IntPtr(-1);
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

    [DllImport("user32.dll")]
    public static extern bool EnumWindows(
        EnumWindowsCallback callback,
        IntPtr parameter);

    [DllImport("user32.dll")]
    public static extern bool EnumChildWindows(
        IntPtr parent,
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

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(
        IntPtr window,
        IntPtr insertAfter,
        int x,
        int y,
        int width,
        int height,
        uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetClassName(
        IntPtr window,
        StringBuilder className,
        int maximumCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(
        IntPtr window,
        StringBuilder text,
        int maximumCount);

    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(
        IntPtr window,
        uint message,
        IntPtr wParam,
        IntPtr lParam);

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

    public static IntPtr FindVisibleWindowForProcess(int processId)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(
            delegate(IntPtr window, IntPtr parameter)
            {
                uint ownerProcessId;
                GetWindowThreadProcessId(window, out ownerProcessId);
                if (ownerProcessId == (uint)processId &&
                    IsWindowVisible(window))
                {
                    found = window;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    public static IntPtr FindVisibleWindowByTitleFragment(
        string titleFragment)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(
            delegate(IntPtr window, IntPtr parameter)
            {
                if (!IsWindowVisible(window))
                {
                    return true;
                }

                var title = new StringBuilder(512);
                GetWindowText(window, title, title.Capacity);
                if (title.ToString().IndexOf(
                        titleFragment,
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found = window;
                    return false;
                }

                return true;
            },
            IntPtr.Zero);
        return found;
    }

    public static void CloseWindow(IntPtr window)
    {
        const uint WmClose = 0x0010;
        SendMessage(
            window,
            WmClose,
            IntPtr.Zero,
            IntPtr.Zero);
    }

    public static IntPtr FindTextInputChild(IntPtr parent)
    {
        IntPtr textInput = IntPtr.Zero;
        IntPtr largest = IntPtr.Zero;
        long largestArea = 0;
        EnumChildWindows(
            parent,
            delegate(IntPtr window, IntPtr parameter)
            {
                if (!IsWindowVisible(window))
                {
                    return true;
                }

                var className = new StringBuilder(256);
                GetClassName(window, className, className.Capacity);
                string name = className.ToString();
                if (name.IndexOf(
                        "RichEdit",
                        StringComparison.OrdinalIgnoreCase) >= 0 ||
                    string.Equals(
                        name,
                        "Edit",
                        StringComparison.OrdinalIgnoreCase))
                {
                    textInput = window;
                    return false;
                }

                Rect rectangle;
                if (GetWindowRect(window, out rectangle))
                {
                    long area =
                        (long)(rectangle.Right - rectangle.Left) *
                        (rectangle.Bottom - rectangle.Top);
                    if (area > largestArea)
                    {
                        largestArea = area;
                        largest = window;
                    }
                }

                return true;
            },
            IntPtr.Zero);
        return textInput != IntPtr.Zero ? textInput : largest;
    }
}
'@

Add-Type -AssemblyName System.Drawing

function Save-WindowScreenshot {
    param(
        [Parameter(Mandatory)][IntPtr]$Window,
        [Parameter(Mandatory)][string]$Path
    )

    [LightTranslateSelectionTestNative+Rect]$rectangle =
        [LightTranslateSelectionTestNative+Rect]::new()
    if (-not [LightTranslateSelectionTestNative]::GetWindowRect(
            $Window,
            [ref]$rectangle)) {
        throw 'Unable to read the translation card bounds.'
    }

    $width = $rectangle.Right - $rectangle.Left
    $height = $rectangle.Bottom - $rectangle.Top
    if ($width -le 0 -or $height -le 0) {
        throw 'The translation card has invalid bounds.'
    }

    $resolvedPath = [IO.Path]::GetFullPath($Path)
    $directory = Split-Path -Parent $resolvedPath
    New-Item -ItemType Directory -Force -Path $directory | Out-Null
    $bitmap = [Drawing.Bitmap]::new($width, $height)
    try {
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.CopyFromScreen(
                $rectangle.Left,
                $rectangle.Top,
                0,
                0,
                [Drawing.Size]::new($width, $height))
        }
        finally {
            $graphics.Dispose()
        }

        $bitmap.Save(
            $resolvedPath,
            [Drawing.Imaging.ImageFormat]::Png)
    }
    finally {
        $bitmap.Dispose()
    }
}

function Wait-ForTitledWindow {
    param(
        [Parameter(Mandatory)][string]$TitleFragment,
        [int]$TimeoutMilliseconds = 8000
    )

    $deadline = [DateTime]::UtcNow.AddMilliseconds(
        $TimeoutMilliseconds)
    do {
        $window =
            [LightTranslateSelectionTestNative]::FindVisibleWindowByTitleFragment(
                $TitleFragment)
        if ($window -ne [IntPtr]::Zero) {
            return $window
        }

        Start-Sleep -Milliseconds 50
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Visible window did not appear for title '$TitleFragment'."
}

function Wait-ForDiagnostic {
    param(
        [Parameter(Mandatory)][string]$Pattern,
        [int]$TimeoutMilliseconds = 8000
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

function Wait-ForDiagnosticCount {
    param(
        [Parameter(Mandatory)][string]$Pattern,
        [Parameter(Mandatory)][int]$ExpectedCount,
        [int]$TimeoutMilliseconds = 8000
    )

    $deadline = [DateTime]::UtcNow.AddMilliseconds(
        $TimeoutMilliseconds)
    do {
        $content = Get-Content -Raw -LiteralPath $diagnostics `
            -ErrorAction SilentlyContinue
        if (([regex]::Matches(
                $content,
                $Pattern)).Count -ge $ExpectedCount) {
            return
        }

        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Diagnostic event count did not reach $ExpectedCount`: $Pattern"
}

if (Get-Process -Name 'LightTranslate' -ErrorAction SilentlyContinue) {
    throw 'Close the installed LightTranslate process before selection validation.'
}

New-Item -ItemType Directory -Force `
    -Path (Split-Path -Parent $testDocument) | Out-Null
Set-Content -LiteralPath $testDocument -Encoding UTF8 -Value @(
    'Translation works in every allowed application.'
    'Double click any English word to show the translation marker.'
)
if (Test-Path -LiteralPath $diagnostics) {
    Remove-Item -LiteralPath $diagnostics -Force
}

[LightTranslateSelectionTestNative+Point]$originalCursor =
    [LightTranslateSelectionTestNative+Point]::new()
if (-not [LightTranslateSelectionTestNative]::GetCursorPos(
        [ref]$originalCursor)) {
    throw 'Unable to read the current cursor position.'
}

try {
    $notepadProcess = Start-Process -FilePath 'notepad.exe' `
        -ArgumentList "`"$testDocument`"" `
        -PassThru
    $notepadWindow = Wait-ForTitledWindow `
        -TitleFragment ([IO.Path]::GetFileName($testDocument))
    $null = [LightTranslateSelectionTestNative]::SetWindowPos(
        $notepadWindow,
        [LightTranslateSelectionTestNative]::HwndTopmost,
        180,
        140,
        900,
        500,
        [LightTranslateSelectionTestNative]::SwpShowWindow)
    Start-Sleep -Milliseconds 500

    $env:LIGHTTRANSLATE_DIAGNOSTICS_PATH = $diagnostics
    $applicationProcess = Start-Process -FilePath $dotnet `
        -ArgumentList @("`"$application`"", '--background') `
        -WindowStyle Hidden `
        -PassThru
    Start-Sleep -Seconds 3
    if ($applicationProcess.HasExited) {
        throw "LightTranslate exited with code $($applicationProcess.ExitCode)."
    }

    [LightTranslateSelectionTestNative+Rect]$notepadRect =
        [LightTranslateSelectionTestNative+Rect]::new()
    if (-not [LightTranslateSelectionTestNative]::GetWindowRect(
            $notepadWindow,
            [ref]$notepadRect)) {
        throw 'Unable to read the Notepad window bounds.'
    }

    $null = [LightTranslateSelectionTestNative]::SetWindowPos(
        $notepadWindow,
        [LightTranslateSelectionTestNative]::HwndTopmost,
        180,
        140,
        900,
        500,
        [LightTranslateSelectionTestNative]::SwpShowWindow)
    $null = [LightTranslateSelectionTestNative]::SetForegroundWindow(
        $notepadWindow)
    Start-Sleep -Milliseconds 300
    $clickX = $notepadRect.Left + 70
    $clickY = $notepadRect.Top + 125
    $null = [LightTranslateSelectionTestNative]::SetCursorPos(
        $clickX,
        $clickY)
    for ($click = 0; $click -lt 2; $click++) {
        [LightTranslateSelectionTestNative]::mouse_event(
            [LightTranslateSelectionTestNative]::MouseLeftDown,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 35
        [LightTranslateSelectionTestNative]::mouse_event(
            [LightTranslateSelectionTestNative]::MouseLeftUp,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 90
    }

    Wait-ForDiagnostic `
        -Pattern '"eventName":"selection_gesture_accepted"'
    Wait-ForDiagnostic `
        -Pattern '"eventName":"selection_captured"'
    $content = Get-Content -Raw -LiteralPath $diagnostics
    if ($content -notmatch '"method":"ClipboardFallback"') {
        throw 'Notepad selection did not use the safe clipboard fallback.'
    }

    $markerWindow =
        [LightTranslateSelectionTestNative]::FindVisibleWindowForProcess(
            $applicationProcess.Id)
    if ($markerWindow -eq [IntPtr]::Zero) {
        throw 'The translation marker window did not appear.'
    }

    $null = [LightTranslateSelectionTestNative]::SetForegroundWindow(
        $notepadWindow)
    $dragStartX = $clickX
    $dragY = $clickY
    $dragEndX = $clickX + 250
    $null = [LightTranslateSelectionTestNative]::SetCursorPos(
        $dragStartX,
        $dragY)
    [LightTranslateSelectionTestNative]::mouse_event(
        [LightTranslateSelectionTestNative]::MouseLeftDown,
        0,
        0,
        0,
        [UIntPtr]::Zero)
    $previousX = $dragStartX
    for ($step = 1; $step -le 12; $step++) {
        $x = [int](
            $dragStartX +
            (($dragEndX - $dragStartX) * $step / 12))
        [LightTranslateSelectionTestNative]::mouse_event(
            [LightTranslateSelectionTestNative]::MouseMove,
            ($x - $previousX),
            0,
            0,
            [UIntPtr]::Zero)
        $previousX = $x
        Start-Sleep -Milliseconds 25
    }

    [LightTranslateSelectionTestNative]::mouse_event(
        [LightTranslateSelectionTestNative]::MouseLeftUp,
        0,
        0,
        0,
        [UIntPtr]::Zero)

    Wait-ForDiagnosticCount `
        -Pattern '"eventName":"selection_gesture_accepted"' `
        -ExpectedCount 2
    Wait-ForDiagnosticCount `
        -Pattern '"eventName":"selection_captured"' `
        -ExpectedCount 2
    $content = Get-Content -Raw -LiteralPath $diagnostics
    if (([regex]::Matches(
            $content,
            '"method":"ClipboardFallback"')).Count -lt 2) {
        throw 'Notepad drag selection did not use the safe clipboard fallback.'
    }

    $markerWindow =
        [LightTranslateSelectionTestNative]::FindVisibleWindowForProcess(
            $applicationProcess.Id)
    if ($markerWindow -eq [IntPtr]::Zero) {
        throw 'The translation marker did not reappear after drag selection.'
    }

    if (-not [string]::IsNullOrWhiteSpace($CaptureCardPath)) {
        [LightTranslateSelectionTestNative+Rect]$markerRect =
            [LightTranslateSelectionTestNative+Rect]::new()
        if (-not [LightTranslateSelectionTestNative]::GetWindowRect(
                $markerWindow,
                [ref]$markerRect)) {
            throw 'Unable to read the translation marker bounds.'
        }

        $null = [LightTranslateSelectionTestNative]::SetCursorPos(
            [int](($markerRect.Left + $markerRect.Right) / 2),
            [int](($markerRect.Top + $markerRect.Bottom) / 2))
        [LightTranslateSelectionTestNative]::mouse_event(
            [LightTranslateSelectionTestNative]::MouseLeftDown,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 45
        [LightTranslateSelectionTestNative]::mouse_event(
            [LightTranslateSelectionTestNative]::MouseLeftUp,
            0,
            0,
            0,
            [UIntPtr]::Zero)

        Wait-ForDiagnostic `
            -Pattern '"eventName":"translation_completed"' `
            -TimeoutMilliseconds 45000
        $translationCard =
            [LightTranslateSelectionTestNative]::FindVisibleWindowByTitleFragment(
                'LightTranslate.TranslationCard')
        if ($translationCard -eq [IntPtr]::Zero) {
            throw 'The completed translation card is not visible.'
        }

        Start-Sleep -Milliseconds 350
        Save-WindowScreenshot `
            -Window $translationCard `
            -Path $CaptureCardPath
        Write-Host "Translation card screenshot: $CaptureCardPath"
    }

    Write-Host 'Allowed-application selection validation passed.'
}
finally {
    $null = [LightTranslateSelectionTestNative]::SetCursorPos(
        $originalCursor.X,
        $originalCursor.Y)

    if ($null -ne $applicationProcess -and
        -not $applicationProcess.HasExited) {
        Stop-Process -Id $applicationProcess.Id -Force `
            -ErrorAction SilentlyContinue
    }

    if ($notepadWindow -ne [IntPtr]::Zero) {
        [LightTranslateSelectionTestNative]::CloseWindow(
            $notepadWindow)
    }
}
