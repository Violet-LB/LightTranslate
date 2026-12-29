namespace LightTranslate.Core.Input;

/// <summary>
/// 统计用户物理按下复制快捷键（Ctrl+C / Ctrl+Insert）的次数。
///
/// 剪贴板回退只用"剪贴板序列号有没有变"判断模拟复制是否成功，无法区分
/// 轻译自己注入的复制和用户在同一捕获窗口里按下的复制。用户在窗口里自己
/// 复制时，旧快照的恢复会覆盖掉他刚复制的内容（表现为"有时能复制、有时
/// 不能"）。调用方在捕获开始时取一次 <see cref="CopyCount"/>，恢复快照前
/// 再取一次，发现变化就放弃恢复。
///
/// 注入事件必须由调用方过滤（低级键盘钩子的 LLKHF_INJECTED），否则轻译
/// 自己的模拟 Ctrl+C 会被算成用户操作。按键抬起事件与统计无关，不处理。
/// </summary>
public sealed class PhysicalCopyShortcutTracker
{
    private const uint VirtualKeyC = 0x43;

    private const uint VirtualKeyInsert = 0x2D;

    private long _copyCount;

    /// <summary>已观察到的物理复制次数，只增不减，可跨线程读取。</summary>
    public long CopyCount => Interlocked.Read(ref _copyCount);

    /// <summary>低级键盘钩子每收到一个按键按下事件调用一次。</summary>
    public void OnKeyEvent(
        bool isKeyDown,
        bool isInjected,
        uint virtualKey,
        bool isControlDown)
    {
        if (!isKeyDown ||
            isInjected ||
            !isControlDown ||
            virtualKey is not (VirtualKeyC or VirtualKeyInsert))
        {
            return;
        }

        Interlocked.Increment(ref _copyCount);
    }
}
