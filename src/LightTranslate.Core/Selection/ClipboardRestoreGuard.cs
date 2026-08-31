namespace LightTranslate.Core.Selection;

public static class ClipboardRestoreGuard
{
    public static bool CanRestore(uint sequenceAfterSimulatedCopy, uint currentSequence) =>
        sequenceAfterSimulatedCopy != 0 &&
        sequenceAfterSimulatedCopy == currentSequence;
}

