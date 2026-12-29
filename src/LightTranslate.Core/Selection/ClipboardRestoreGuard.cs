namespace LightTranslate.Core.Selection;

public static class ClipboardRestoreGuard
{
    public static bool CanRestore(uint sequenceAfterSimulatedCopy, uint currentSequence) =>
        sequenceAfterSimulatedCopy != 0 &&
        sequenceAfterSimulatedCopy == currentSequence;

    /// <summary>
    /// 捕获窗口内检测到用户自己按下复制快捷键时不得恢复旧快照：此时剪贴板
    /// 上的新内容归属用户，而不是轻译注入的模拟复制。序列号检查只能发现
    /// "之后又变了"，发现不了"变的那次就是用户按的"，所以必须单独判定。
    /// </summary>
    public static bool CanRestore(
        uint sequenceAfterSimulatedCopy,
        uint currentSequence,
        bool userCopyDetected) =>
        !userCopyDetected &&
        CanRestore(sequenceAfterSimulatedCopy, currentSequence);
}

