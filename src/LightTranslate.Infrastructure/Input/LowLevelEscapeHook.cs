using System.Runtime.InteropServices;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Input;

public sealed class LowLevelEscapeHook : IDisposable
{
    private readonly LowLevelHookHost _host;

    public LowLevelEscapeHook()
    {
        _host = new LowLevelHookHost(
            NativeMethods.WhKeyboardLl,
            "LightTranslate.KeyboardHook",
            "无法安装全局键盘钩子。",
            ProcessHookEvent);
    }

    public event EventHandler? EscapePressed;

    internal uint HookThreadId => _host.ThreadId;

    public void Start() => _host.Start();

    public void Dispose() => _host.Dispose();

    private void ProcessHookEvent(int code, nint wParam, nint lParam)
    {
        if (code >= NativeMethods.HcAction &&
            (wParam == NativeMethods.WmKeyDown || wParam == NativeMethods.WmSysKeyDown))
        {
            var data = Marshal.PtrToStructure<NativeMethods.KeyboardLowLevelHookData>(lParam);
            if (data.VirtualKeyCode == NativeMethods.VkEscape)
            {
                _host.Post(() =>
                    EscapePressed?.Invoke(this, EventArgs.Empty));
            }
        }
    }
}
