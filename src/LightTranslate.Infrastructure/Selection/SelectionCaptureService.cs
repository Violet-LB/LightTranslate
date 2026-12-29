using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.Infrastructure.Selection;

public sealed class SelectionCaptureService
{
    private static readonly TimeSpan UiAutomationTimeout =
        TimeSpan.FromMilliseconds(1200);

    private readonly WindowProcessService _windows;
    private readonly ISelectionReader _uiAutomationReader;
    private readonly ISelectionReader _clipboardReader;
    private readonly Func<string?, bool> _isApplicationAllowed;
    private readonly Func<string?, bool> _canUseUiAutomation;
    private readonly Func<string?, bool> _canUseClipboardFallback;

    public static bool ModifiersHeld => NativeCopyInput.GetPressedModifier() is not null;

    public SelectionCaptureService(
        WindowProcessService windows,
        ISelectionReader uiAutomationReader,
        ISelectionReader clipboardReader,
        Func<string?, bool> isApplicationAllowed,
        Func<string?, bool> canUseUiAutomation,
        Func<string?, bool> canUseClipboardFallback)
    {
        _windows = windows;
        _uiAutomationReader = uiAutomationReader;
        _clipboardReader = clipboardReader;
        _isApplicationAllowed = isApplicationAllowed;
        _canUseUiAutomation = canUseUiAutomation;
        _canUseClipboardFallback = canUseClipboardFallback;
    }

    public async Task<SelectionReadResult> CaptureAsync(
        ScreenPoint releasePoint,
        CancellationToken cancellationToken,
        bool keyboard = false,
        nint expectedWindow = default)
    {
        var initialForeground = _windows.GetForegroundWindow();
        if (initialForeground is null || (expectedWindow != 0 && initialForeground.Handle != expectedWindow))
        {
            return SelectionReadResult.Failure(
                "无法识别当前前台软件。");
        }

        if (!_isApplicationAllowed(initialForeground.ProcessName))
        {
            return SelectionReadResult.Failure(
                "当前软件已在划词翻译禁用名单中。");
        }

        if (_canUseUiAutomation(initialForeground.ProcessName))
        {
            try
            {
                var read = keyboard && _uiAutomationReader is UiAutomationSelectionReader browser
                    ? browser.ReadFocusedAsync(cancellationToken)
                    : _uiAutomationReader.TryReadAsync(releasePoint, cancellationToken);
                var automationResult = await read.WaitAsync(
                        UiAutomationTimeout,
                        cancellationToken);
                if (_windows.GetForegroundWindow()?.Handle != initialForeground.Handle)
                    return SelectionReadResult.Failure("选取窗口已变化。");
                if (automationResult.IsProtected || automationResult.IsSuccess)
                {
                    return automationResult;
                }
            }
            catch (TimeoutException)
            {
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var currentForeground = _windows.GetForegroundWindow();
        if (currentForeground is null ||
            currentForeground.Handle != initialForeground.Handle ||
            !_isApplicationAllowed(currentForeground.ProcessName))
        {
            return SelectionReadResult.Failure(
                "读取期间前台窗口已变化。");
        }

        if (!_canUseClipboardFallback(currentForeground.ProcessName))
        {
            return SelectionReadResult.Failure(
                "当前软件未使用 Ctrl+C 剪贴板回退。");
        }

        return await _clipboardReader.TryReadAsync(
            releasePoint,
            cancellationToken);
    }
}
