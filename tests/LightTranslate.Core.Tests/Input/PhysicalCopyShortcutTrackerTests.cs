using LightTranslate.Core.Input;

namespace LightTranslate.Core.Tests.Input;

public sealed class PhysicalCopyShortcutTrackerTests
{
    [Theory]
    [InlineData(0x43u)]
    [InlineData(0x2Du)]
    public void OnKeyEvent_CountsPhysicalCopyShortcuts(
        uint virtualKey)
    {
        var tracker = new PhysicalCopyShortcutTracker();

        tracker.OnKeyEvent(
            isKeyDown: true,
            isInjected: false,
            virtualKey: virtualKey,
            isControlDown: true);

        Assert.Equal(1L, tracker.CopyCount);
    }

    [Fact]
    public void OnKeyEvent_IgnoresInjectedCopy()
    {
        var tracker = new PhysicalCopyShortcutTracker();

        tracker.OnKeyEvent(
            isKeyDown: true,
            isInjected: true,
            virtualKey: 0x43u,
            isControlDown: true);

        Assert.Equal(0L, tracker.CopyCount);
    }

    [Theory]
    [InlineData(false, false, 0x43u, true)]
    [InlineData(true, false, 0x43u, false)]
    [InlineData(true, false, 0x41u, true)]
    public void OnKeyEvent_IgnoresEventsThatAreNotPhysicalCopies(
        bool isKeyDown,
        bool isInjected,
        uint virtualKey,
        bool isControlDown)
    {
        var tracker = new PhysicalCopyShortcutTracker();

        tracker.OnKeyEvent(
            isKeyDown,
            isInjected,
            virtualKey,
            isControlDown);

        Assert.Equal(0L, tracker.CopyCount);
    }

    [Fact]
    public void OnKeyEvent_AccumulatesRepeatedCopies()
    {
        var tracker = new PhysicalCopyShortcutTracker();

        for (var index = 0; index < 3; index++)
        {
            tracker.OnKeyEvent(
                isKeyDown: true,
                isInjected: false,
                virtualKey: 0x43u,
                isControlDown: true);
        }

        Assert.Equal(3L, tracker.CopyCount);
    }
}
