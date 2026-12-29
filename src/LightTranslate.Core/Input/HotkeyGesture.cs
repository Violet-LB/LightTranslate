namespace LightTranslate.Core.Input;

public sealed record HotkeyGesture(
    HotkeyModifiers Modifiers,
    uint VirtualKey,
    string DisplayText);
