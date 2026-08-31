using System.ComponentModel;
using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Input;

public sealed class ForegroundWindowWatcher : IDisposable
{
    private readonly NativeMethods.WinEventProcedure _callback;
    private nint _hook;

    public ForegroundWindowWatcher()
    {
        _callback = OnForegroundChanged;
    }

    public event EventHandler<nint>? ForegroundChanged;

    public void Start()
    {
        if (_hook != nint.Zero)
        {
            return;
        }

        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventSystemForeground,
            NativeMethods.EventSystemForeground,
            nint.Zero,
            _callback,
            0,
            0,
            NativeMethods.WineventOutOfContext);

        if (_hook == nint.Zero)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "无法监听前台窗口变化。");
        }
    }

    public void Dispose()
    {
        if (_hook == nint.Zero)
        {
            return;
        }

        NativeMethods.UnhookWinEvent(_hook);
        _hook = nint.Zero;
        GC.SuppressFinalize(this);
    }

    private void OnForegroundChanged(
        nint hook,
        uint eventType,
        nint window,
        int objectId,
        int childId,
        uint eventThread,
        uint eventTime)
    {
        if (window != nint.Zero)
        {
            ForegroundChanged?.Invoke(this, window);
        }
    }
}

