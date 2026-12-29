using System.Runtime.InteropServices;
using System.Windows.Interop;
using LightTranslate.Core.Input;

namespace LightTranslate.App;

internal sealed class GlobalHotkeyService : IDisposable
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyId = 0x4C54;
    private readonly HwndSource _source;
    private HotkeyGesture? _registeredGesture;

    internal GlobalHotkeyService()
    {
        var parameters = new HwndSourceParameters(
            "LightTranslate.Hotkey")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0,
            ParentWindow = new nint(-3)
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WindowProcedure);
    }

    internal event EventHandler? Pressed;

    internal bool TryRegister(
        HotkeyGesture gesture,
        out string? errorMessage)
    {
        ArgumentNullException.ThrowIfNull(gesture);
        var previous = _registeredGesture;
        Unregister();

        if (RegisterHotKey(
                _source.Handle,
                HotkeyId,
                (uint)gesture.Modifiers,
                gesture.VirtualKey))
        {
            _registeredGesture = gesture;
            errorMessage = null;
            return true;
        }

        if (previous is not null &&
            RegisterHotKey(
                _source.Handle,
                HotkeyId,
                (uint)previous.Modifiers,
                previous.VirtualKey))
        {
            _registeredGesture = previous;
        }

        errorMessage = "快捷键已被其他程序占用。";
        return false;
    }

    public void Dispose()
    {
        Unregister();
        _source.RemoveHook(WindowProcedure);
        _source.Dispose();
    }

    internal void Unregister()
    {
        if (_registeredGesture is null)
        {
            return;
        }

        _ = UnregisterHotKey(_source.Handle, HotkeyId);
        _registeredGesture = null;
    }

    private nint WindowProcedure(
        nint window,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (message == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            Pressed?.Invoke(this, EventArgs.Empty);
        }

        return nint.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(
        nint window,
        int id,
        uint modifiers,
        uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(nint window, int id);
}
