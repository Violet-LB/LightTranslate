using System.Runtime.InteropServices;
using LightTranslate.Core.Input;
using LightTranslate.Infrastructure.Interop;

namespace LightTranslate.Infrastructure.Input;

public sealed class LowLevelEscapeHook : IDisposable
{
    private readonly LowLevelHookHost _host;
    private readonly PhysicalCopyShortcutTracker _physicalCopy = new();

    public LowLevelEscapeHook()
    {
        _host = new LowLevelHookHost(
            NativeMethods.WhKeyboardLl,
            "LightTranslate.KeyboardHook",
            "无法安装全局键盘钩子。",
            ProcessHookEvent);
    }

    public event EventHandler? EscapePressed;

    /// <summary>
    /// 用户物理按下复制快捷键（Ctrl+C / Ctrl+Insert）的累计次数。剪贴板回退
    /// 用它识别"捕获窗口内用户自己按了复制"：此时不能恢复旧快照，否则会把
    /// 用户刚复制的内容覆盖掉。轻译自己注入的事件不计入。
    /// </summary>
    public long PhysicalCopyCount => _physicalCopy.CopyCount;

    internal uint HookThreadId => _host.ThreadId;

    public void Start() => _host.Start();

    public void Dispose() => _host.Dispose();

    private void ProcessHookEvent(int code, nint wParam, nint lParam)
    {
        if (code < NativeMethods.HcAction ||
            (wParam != NativeMethods.WmKeyDown &&
             wParam != NativeMethods.WmSysKeyDown))
        {
            return;
        }

        var data = Marshal.PtrToStructure<
            NativeMethods.KeyboardLowLevelHookData>(lParam);
        if (data.VirtualKeyCode == NativeMethods.VkEscape)
        {
            _host.Post(() =>
                EscapePressed?.Invoke(this, EventArgs.Empty));
        }

        // 轻译自己的模拟 Ctrl+C 也会经过这个钩子，靠 LLKHF_INJECTED
        // 把注入事件排除掉，只统计用户物理按下的复制。
        _physicalCopy.OnKeyEvent(
            isKeyDown: true,
            isInjected:
                (data.Flags & NativeMethods.LlkhfInjected) != 0,
            virtualKey: data.VirtualKeyCode,
            isControlDown: IsControlPhysicallyDown());
    }

    private static bool IsControlPhysicallyDown() =>
        (NativeMethods.GetAsyncKeyState(
            NativeMethods.VkControl) & 0x8000) != 0;
}
