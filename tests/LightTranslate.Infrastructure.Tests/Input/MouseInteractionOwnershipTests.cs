using LightTranslate.Infrastructure.Input;

namespace LightTranslate.Infrastructure.Tests.Input;

public sealed class MouseInteractionOwnershipTests
{
    [Fact]
    public void IsCurrentProcessInteraction_KeepsDragOwnedAfterLeavingWindow()
    {
        var isOwned =
            MouseInteractionOwnership.IsCurrentProcessInteraction(
                pressStartedInCurrentProcess: true,
                eventIsOverCurrentProcessWindow: false);

        Assert.True(isOwned);
    }

    [Fact]
    public void IsCurrentProcessInteraction_RejectsEntirelyExternalGesture()
    {
        var isOwned =
            MouseInteractionOwnership.IsCurrentProcessInteraction(
                pressStartedInCurrentProcess: false,
                eventIsOverCurrentProcessWindow: false);

        Assert.False(isOwned);
    }
}
