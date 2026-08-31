namespace LightTranslate.Infrastructure.Input;

internal static class MouseInteractionOwnership
{
    internal static bool IsCurrentProcessInteraction(
        bool pressStartedInCurrentProcess,
        bool eventIsOverCurrentProcessWindow) =>
        pressStartedInCurrentProcess ||
        eventIsOverCurrentProcessWindow;
}
