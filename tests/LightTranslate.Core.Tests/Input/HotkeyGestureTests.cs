using LightTranslate.Core.Input;

namespace LightTranslate.Core.Tests.Input;

/// <summary>
/// 快捷键解析的通用契约：格式化与等价比较。这些断言对 OCR 与中译英两条链路都成立，
/// 与具体功能无关。
/// </summary>
public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("F8", 0x77, "F8")]
    [InlineData("f1", 0x70, "F1")]
    [InlineData("F11", 0x7A, "F11")]
    public void TryParse_AcceptsFunctionKeys(
        string text,
        uint expectedKey,
        string expectedDisplay)
    {
        Assert.True(HotkeyGestureParser.TryParse(text, out var gesture));
        Assert.NotNull(gesture);
        Assert.Equal(expectedKey, gesture.VirtualKey);
        Assert.Equal(expectedDisplay, gesture.DisplayText);
        Assert.Equal(HotkeyModifiers.NoRepeat, gesture.Modifiers);
    }

    [Theory]
    [InlineData("O")]
    [InlineData("9")]
    [InlineData("Ctrl+Shift+O")]
    [InlineData("Alt+F8")]
    [InlineData("F12")]
    [InlineData("")]
    public void TryParse_RejectsEverythingElse(string text) =>
        Assert.False(HotkeyGestureParser.TryParse(text, out _));

    [Fact]
    public void Format_KeepsFunctionKeyText()
    {
        Assert.True(HotkeyGestureParser.TryParse("F9", out var gesture));
        Assert.Equal("F9", HotkeyGestureParser.Format(gesture!));
    }

    [Fact]
    public void AreEquivalent_ComparesKeyAndModifiersNotSpelling()
    {
        Assert.True(HotkeyGestureParser.TryParse("F8", out var first));
        Assert.True(HotkeyGestureParser.TryParse("f8", out var second));
        Assert.True(HotkeyGestureParser.AreEquivalent(first, second));

        Assert.True(HotkeyGestureParser.TryParse("F9", out var third));
        Assert.False(HotkeyGestureParser.AreEquivalent(first, third));
    }

    [Fact]
    public void AreEquivalent_TreatsNullAsNotEquivalent()
    {
        Assert.True(HotkeyGestureParser.TryParse("F8", out var gesture));
        Assert.False(HotkeyGestureParser.AreEquivalent(gesture, null));
        Assert.False(HotkeyGestureParser.AreEquivalent(null, null));
        Assert.False(HotkeyGestureParser.AreEquivalent(null, null));
    }

    [Fact]
    public void Normalize_MapsEquivalentSpellingsToOneKey()
    {
        Assert.Equal(
            HotkeyGestureParser.Normalize("F8"),
            HotkeyGestureParser.Normalize("f8"));
        Assert.NotEqual(
            HotkeyGestureParser.Normalize("F8"),
            HotkeyGestureParser.Normalize("F9"));
        Assert.Equal(string.Empty, HotkeyGestureParser.Normalize("D"));
        Assert.Equal(string.Empty, HotkeyGestureParser.Normalize(null));
    }
}
