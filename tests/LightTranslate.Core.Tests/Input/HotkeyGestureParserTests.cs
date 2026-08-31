using LightTranslate.Core.Input;

namespace LightTranslate.Core.Tests.Input;

public sealed class HotkeyGestureParserTests
{
    [Theory]
    [InlineData("F1", "F1", 0x70)]
    [InlineData("f8", "F8", 0x77)]
    [InlineData(" F11 ", "F11", 0x7A)]
    public void TryParse_AcceptsSingleFunctionKeys(
        string text,
        string expectedDisplay,
        uint expectedKey)
    {
        var parsed = HotkeyGestureParser.TryParse(text, out var gesture);

        Assert.True(parsed);
        Assert.NotNull(gesture);
        Assert.Equal(expectedDisplay, gesture.DisplayText);
        Assert.Equal(expectedKey, gesture.VirtualKey);
        Assert.Equal(
            HotkeyModifiers.NoRepeat,
            gesture.Modifiers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("O")]
    [InlineData("9")]
    [InlineData("Ctrl")]
    [InlineData("Ctrl+Shift")]
    [InlineData("Ctrl+Shift+O")]
    [InlineData("Alt+F8")]
    [InlineData("F12")]
    [InlineData("F13")]
    public void TryParse_RejectsInvalidOrUnsafeGestures(string text)
    {
        Assert.False(HotkeyGestureParser.TryParse(text, out var gesture));
        Assert.Null(gesture);
    }
}
