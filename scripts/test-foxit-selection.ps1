[CmdletBinding()]
param(
    [string]$TitleFragment = 'selection-test.pdf',
    [switch]$VerifyCardDrag,
    [ValidateSet('Drag', 'DoubleClick')]
    [string]$Gesture = 'Drag'
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$dotnet = Join-Path $projectRoot '.dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -ErrorAction Stop).Source }
$application = Join-Path $projectRoot `
    'src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.dll'
$diagnostics = Join-Path $projectRoot `
    'artifacts\foxit-selection.jsonl'
$applicationProcess = $null

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class LightTranslateFoxitTestNative
{
    public const uint MouseLeftDown = 0x0002;
    public const uint MouseLeftUp = 0x0004;
    public const uint MouseMove = 0x0001;
    public const uint MouseAbsolute = 0x8000;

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
    public static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowText(
        IntPtr window,
        StringBuilder text,
        int maximumCount);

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

    public static void MoveMouseAbsolute(int x, int y)
    {
        int width = Math.Max(2, GetSystemMetrics(0));
        int height = Math.Max(2, GetSystemMetrics(1));
        uint normalizedX = (uint)Math.Round(
            x * 65535d / (width - 1));
        uint normalizedY = (uint)Math.Round(
            y * 65535d / (height - 1));
        mouse_event(
            MouseMove | MouseAbsolute,
            normalizedX,
            normalizedY,
            0,
            UIntPtr.Zero);
    }
}
'@

function Invoke-Click {
    param(
        [Parameter(Mandatory)][int]$X,
        [Parameter(Mandatory)][int]$Y
    )

    $null = [LightTranslateFoxitTestNative]::SetCursorPos($X, $Y)
    [LightTranslateFoxitTestNative]::mouse_event(
        [LightTranslateFoxitTestNative]::MouseLeftDown,
        0,
        0,
        0,
        [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 45
    [LightTranslateFoxitTestNative]::mouse_event(
        [LightTranslateFoxitTestNative]::MouseLeftUp,
        0,
        0,
        0,
        [UIntPtr]::Zero)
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
            return $content
        }

        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Diagnostic event did not appear: $Pattern"
}

if (Get-Process -Name 'LightTranslate' -ErrorAction SilentlyContinue) {
    throw 'Close the installed LightTranslate process before Foxit validation.'
}

$foxitWindow =
    [LightTranslateFoxitTestNative]::FindVisibleWindowByTitleFragment(
        $TitleFragment)
if ($foxitWindow -eq [IntPtr]::Zero) {
    throw "A visible Foxit test window was not found: $TitleFragment"
}

[LightTranslateFoxitTestNative+Rect]$foxitRect =
    [LightTranslateFoxitTestNative+Rect]::new()
if (-not [LightTranslateFoxitTestNative]::GetWindowRect(
        $foxitWindow,
        [ref]$foxitRect)) {
    throw 'Unable to read the Foxit window bounds.'
}

$width = $foxitRect.Right - $foxitRect.Left
$height = $foxitRect.Bottom - $foxitRect.Top
if ($width -lt 900 -or $height -lt 600) {
    throw 'The Foxit window is too small for deterministic selection testing.'
}

[LightTranslateFoxitTestNative+Point]$originalCursor =
    [LightTranslateFoxitTestNative+Point]::new()
if (-not [LightTranslateFoxitTestNative]::GetCursorPos(
        [ref]$originalCursor)) {
    throw 'Unable to read the current cursor position.'
}

if (Test-Path -LiteralPath $diagnostics) {
    Remove-Item -LiteralPath $diagnostics -Force
}

try {
    $env:LIGHTTRANSLATE_DIAGNOSTICS_PATH = $diagnostics
    $applicationProcess = Start-Process -FilePath $dotnet `
        -ArgumentList @("`"$application`"", '--background') `
        -WindowStyle Hidden `
        -PassThru
    Start-Sleep -Seconds 3
    if ($applicationProcess.HasExited) {
        throw "LightTranslate exited with code $($applicationProcess.ExitCode)."
    }

    $null = [LightTranslateFoxitTestNative]::SetForegroundWindow(
        $foxitWindow)
    Start-Sleep -Milliseconds 350

    $selectToolX = $foxitRect.Left + [int]($width * 0.043)
    $selectToolY = $foxitRect.Top + [int]($height * 0.105)
    Invoke-Click -X $selectToolX -Y $selectToolY
    Start-Sleep -Milliseconds 300

    if ($Gesture -eq 'DoubleClick') {
        $wordX = $foxitRect.Left + [int]($width * 0.405)
        $wordY = $foxitRect.Top + [int]($height * 0.622)
        Invoke-Click -X $wordX -Y $wordY
        Start-Sleep -Milliseconds 90
        Invoke-Click -X $wordX -Y $wordY
    }
    else {
        $startX = $foxitRect.Left + [int]($width * 0.145)
        $selectionY = $foxitRect.Top + [int]($height * 0.56)
        $endX = $foxitRect.Left + [int]($width * 0.66)
        $null = [LightTranslateFoxitTestNative]::SetCursorPos(
            $startX,
            $selectionY)
        [LightTranslateFoxitTestNative]::mouse_event(
            [LightTranslateFoxitTestNative]::MouseLeftDown,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        for ($step = 1; $step -le 20; $step++) {
            $x = [int](
                $startX +
                (($endX - $startX) * $step / 20))
            [LightTranslateFoxitTestNative]::MoveMouseAbsolute(
                $x,
                $selectionY)
            Start-Sleep -Milliseconds 18
        }

        [LightTranslateFoxitTestNative]::mouse_event(
            [LightTranslateFoxitTestNative]::MouseLeftUp,
            0,
            0,
            0,
            [UIntPtr]::Zero)
    }

    $content = Wait-ForDiagnostic `
        -Pattern '"eventName":"selection_captured"' `
        -TimeoutMilliseconds 10000
    if ($content -notmatch '"process":"FoxitPDFEditor"') {
        throw 'The accepted selection did not originate from Foxit.'
    }

    $selectionIcon =
        [LightTranslateFoxitTestNative]::FindVisibleWindowByTitleFragment(
            'LightTranslate.SelectionIcon')
    if ($selectionIcon -eq [IntPtr]::Zero) {
        throw 'Foxit text was captured but the translation marker is not visible.'
    }

    if ($VerifyCardDrag) {
        [LightTranslateFoxitTestNative+Rect]$iconRect =
            [LightTranslateFoxitTestNative+Rect]::new()
        if (-not [LightTranslateFoxitTestNative]::GetWindowRect(
                $selectionIcon,
                [ref]$iconRect)) {
            throw 'Unable to read the translation marker bounds.'
        }

        Invoke-Click `
            -X ([int](($iconRect.Left + $iconRect.Right) / 2)) `
            -Y ([int](($iconRect.Top + $iconRect.Bottom) / 2))
        $content = Wait-ForDiagnostic `
            -Pattern '"eventName":"translation_completed"' `
            -TimeoutMilliseconds 45000

        $translationCard =
            [LightTranslateFoxitTestNative]::FindVisibleWindowByTitleFragment(
                'LightTranslate.TranslationCard')
        if ($translationCard -eq [IntPtr]::Zero) {
            throw 'The completed translation card is not visible.'
        }

        [LightTranslateFoxitTestNative+Rect]$cardRect =
            [LightTranslateFoxitTestNative+Rect]::new()
        if (-not [LightTranslateFoxitTestNative]::GetWindowRect(
                $translationCard,
                [ref]$cardRect)) {
            throw 'Unable to read the translation card bounds.'
        }

        $dragStartX = $cardRect.Left + 105
        $dragStartY = $cardRect.Top + 36
        $dragEndX = $dragStartX + 320
        $dragEndY = $dragStartY + 120
        $null = [LightTranslateFoxitTestNative]::SetCursorPos(
            $dragStartX,
            $dragStartY)
        [LightTranslateFoxitTestNative]::mouse_event(
            [LightTranslateFoxitTestNative]::MouseLeftDown,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        for ($step = 1; $step -le 16; $step++) {
            [LightTranslateFoxitTestNative]::MoveMouseAbsolute(
                [int](
                    $dragStartX +
                    (($dragEndX - $dragStartX) * $step / 16)),
                [int](
                    $dragStartY +
                    (($dragEndY - $dragStartY) * $step / 16)))
            Start-Sleep -Milliseconds 22
        }

        [LightTranslateFoxitTestNative]::mouse_event(
            [LightTranslateFoxitTestNative]::MouseLeftUp,
            0,
            0,
            0,
            [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 700

        $translationCardAfterDrag =
            [LightTranslateFoxitTestNative]::FindVisibleWindowByTitleFragment(
                'LightTranslate.TranslationCard')
        if ($translationCardAfterDrag -eq [IntPtr]::Zero) {
            throw 'The completed translation card disappeared after dragging.'
        }

        $content = Get-Content -Raw -LiteralPath $diagnostics
        if (([regex]::Matches(
                $content,
                '"eventName":"selection_gesture_accepted"')).Count -ne 1) {
            throw 'Dragging the translation card triggered a new selection gesture.'
        }

        Write-Host 'Completed translation card drag validation passed.'
    }

    $foxit = Get-Process -Name FoxitPDFEditor `
        -ErrorAction Stop |
        Where-Object { $_.MainWindowHandle -ne 0 } |
        Select-Object -First 1
    if ($null -eq $foxit -or -not $foxit.Responding) {
        throw 'Foxit became unresponsive during selection capture.'
    }

    $method = if ($content -match '"method":"UiAutomation"') {
        'UiAutomation'
    }
    elseif ($content -match '"method":"ClipboardFallback"') {
        'ClipboardFallback'
    }
    elseif ($content -match '"method":"Ocr"') {
        'Ocr'
    }
    else {
        'Unknown'
    }

    Write-Host "Foxit selection validation passed using $method."
}
finally {
    Remove-Item Env:LIGHTTRANSLATE_DIAGNOSTICS_PATH `
        -ErrorAction SilentlyContinue
    $null = [LightTranslateFoxitTestNative]::SetCursorPos(
        $originalCursor.X,
        $originalCursor.Y)
    if ($null -ne $applicationProcess -and
        -not $applicationProcess.HasExited) {
        Stop-Process -Id $applicationProcess.Id -Force `
            -ErrorAction SilentlyContinue
    }
}
