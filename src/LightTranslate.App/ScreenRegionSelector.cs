using System.Runtime.InteropServices;
using System.Windows.Input;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

internal sealed class ScreenRegionSelector
{
    private readonly List<ScreenSelectionOverlayWindow> _windows = [];
    private TaskCompletionSource<ScreenRect?>? _completion;
    private ScreenPoint _start;
    private bool _isSelecting;

    internal Task<ScreenRect?> SelectAsync()
    {
        if (_completion is not null)
        {
            return _completion.Task;
        }

        var monitors = DisplayMonitorService.GetMonitors();
        if (monitors.Count == 0)
        {
            throw new InvalidOperationException("没有可用显示器。");
        }

        _completion = new TaskCompletionSource<ScreenRect?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        GetCursorPos(out var cursor);
        foreach (var monitor in monitors)
        {
            var shouldActivate =
                cursor.X >= monitor.Bounds.Left &&
                cursor.X < monitor.Bounds.Right &&
                cursor.Y >= monitor.Bounds.Top &&
                cursor.Y < monitor.Bounds.Bottom;
            var window = new ScreenSelectionOverlayWindow(
                this,
                monitor,
                shouldActivate);
            _windows.Add(window);
            window.Show();
        }

        return _completion.Task;
    }

    internal void BeginSelection()
    {
        if (!TryGetCursorPosition(out _start))
        {
            Cancel();
            return;
        }

        _isSelecting = true;
        UpdateSelection();
    }

    internal void UpdateSelection()
    {
        if (!_isSelecting ||
            !TryGetCursorPosition(out var current))
        {
            return;
        }

        var selection = Normalize(_start, current);
        foreach (var window in _windows)
        {
            window.UpdateSelection(selection);
        }
    }

    internal void CompleteSelection()
    {
        if (!_isSelecting ||
            !TryGetCursorPosition(out var current))
        {
            Cancel();
            return;
        }

        var selection = Normalize(_start, current);
        _isSelecting = false;
        CloseWindows();
        var completion = _completion;
        _completion = null;
        completion?.TrySetResult(
            selection.Width >= 5 && selection.Height >= 5
                ? selection
                : null);
    }

    internal void Cancel()
    {
        _isSelecting = false;
        CloseWindows();
        var completion = _completion;
        _completion = null;
        completion?.TrySetResult(null);
    }

    private void CloseWindows()
    {
        foreach (var window in _windows)
        {
            window.Close();
        }

        _windows.Clear();
    }

    private static ScreenRect Normalize(
        ScreenPoint first,
        ScreenPoint second)
    {
        var left = Math.Min(first.X, second.X);
        var top = Math.Min(first.Y, second.Y);
        return new ScreenRect(
            left,
            top,
            Math.Max(first.X, second.X) - left,
            Math.Max(first.Y, second.Y) - top);
    }

    private static bool TryGetCursorPosition(out ScreenPoint point)
    {
        if (GetCursorPos(out var nativePoint))
        {
            point = new ScreenPoint(nativePoint.X, nativePoint.Y);
            return true;
        }

        point = default;
        return false;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);
}
