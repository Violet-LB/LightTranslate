using LightTranslate.Core.Selection;

namespace LightTranslate.Core.Tests.Selection;

public sealed class ClipboardRestoreGuardTests
{
    [Fact]
    public void CanRestore_AllowsUnchangedClipboardAfterSimulatedCopy()
    {
        Assert.True(ClipboardRestoreGuard.CanRestore(42, 42));
    }

    [Theory]
    [InlineData(42u, 43u)]
    [InlineData(0u, 0u)]
    [InlineData(0u, 1u)]
    public void CanRestore_RejectsClipboardCompetition(uint copied, uint current)
    {
        Assert.False(ClipboardRestoreGuard.CanRestore(copied, current));
    }

    [Fact]
    public void CanRestore_RejectsRestoreWhenUserCopiedDuringCapture()
    {
        Assert.False(
            ClipboardRestoreGuard.CanRestore(
                42,
                42,
                userCopyDetected: true));
    }

    [Fact]
    public void CanRestore_AllowsUnchangedClipboardWithoutUserCopy()
    {
        Assert.True(
            ClipboardRestoreGuard.CanRestore(
                42,
                42,
                userCopyDetected: false));
    }

    [Theory]
    [InlineData(42u, 43u)]
    [InlineData(0u, 0u)]
    public void CanRestore_RejectsCompetitionEvenWithoutUserCopy(
        uint copied,
        uint current)
    {
        Assert.False(
            ClipboardRestoreGuard.CanRestore(
                copied,
                current,
                userCopyDetected: false));
    }
}
