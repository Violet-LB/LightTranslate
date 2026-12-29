using LightTranslate.Core.Input;

namespace LightTranslate.Core.Tests.Input;

/// <summary>
/// 文档翻译快捷键的组合语法。既有 <see cref="HotkeyGestureParser.TryParse"/> 的
/// 单功能键行为由 HotkeyGestureParserTests 锁定，本文件只验证新增的组合入口。
/// </summary>
public sealed class HotkeyGestureComboTests
{
    [Theory]
    [InlineData("Ctrl+Alt+D", 0x44, "Ctrl+Alt+D")]
    [InlineData("ctrl+alt+d", 0x44, "Ctrl+Alt+D")]
    [InlineData("Alt+Ctrl+D", 0x44, "Ctrl+Alt+D")]
    [InlineData("Ctrl+Shift+Alt+D", 0x44, "Ctrl+Alt+Shift+D")]
    [InlineData("Ctrl+Alt+9", 0x39, "Ctrl+Alt+9")]
    public void TryParseDocumentHotkey_AcceptsCtrlAltPlusSingleKey(
        string text,
        uint expectedKey,
        string expectedDisplay)
    {
        var parsed = HotkeyGestureParser.TryParseDocumentHotkey(
            text,
            out var gesture);

        Assert.True(parsed);
        Assert.NotNull(gesture);
        Assert.Equal(expectedKey, gesture.VirtualKey);
        Assert.True(gesture.Modifiers.HasFlag(HotkeyModifiers.Control));
        Assert.True(gesture.Modifiers.HasFlag(HotkeyModifiers.Alt));
        Assert.True(gesture.Modifiers.HasFlag(HotkeyModifiers.NoRepeat));
        Assert.Equal(expectedDisplay, HotkeyGestureParser.Format(gesture));
    }

    [Theory]
    [InlineData("F8")]
    [InlineData("D")]
    [InlineData("d")]
    [InlineData("9")]
    [InlineData("Ctrl+D")]
    [InlineData("Alt+D")]
    [InlineData("Shift+D")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+Alt+F8")]
    [InlineData("Ctrl+Alt+DD")]
    [InlineData("Ctrl+Alt+文")]
    [InlineData("Ctrl++Alt+D")]
    [InlineData("Ctrl+Alt+")]
    [InlineData("Ctrl+Ctrl+Alt+D")]
    public void TryParseDocumentHotkey_RejectsGesturesThatWouldHijackTyping(
        string text) =>
        Assert.False(
            HotkeyGestureParser.TryParseDocumentHotkey(text, out var gesture));

    [Theory]
    [InlineData("Ctrl+Alt+D")]
    [InlineData("Alt+Ctrl+D")]
    [InlineData("Ctrl+Shift+Alt+D")]
    [InlineData("Ctrl+Alt+F8")]
    public void TryParse_KeepsRejectingCombinationsForExistingFeatures(string text) =>
        Assert.False(HotkeyGestureParser.TryParse(text, out var gesture));

    [Fact]
    public void Format_ReturnsCanonicalTextForCombination()
    {
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "alt+ctrl+d",
            out var gesture));

        Assert.Equal("Ctrl+Alt+D", HotkeyGestureParser.Format(gesture!));
    }

    [Fact]
    public void Format_KeepsLegacyFunctionKeyText()
    {
        Assert.True(HotkeyGestureParser.TryParse("F8", out var gesture));

        Assert.Equal("F8", HotkeyGestureParser.Format(gesture!));
    }

    [Fact]
    public void AreEquivalent_ComparesKeyAndModifiersNotSpelling()
    {
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "Ctrl+Alt+D",
            out var first));
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "alt+ctrl+d",
            out var second));
        Assert.True(HotkeyGestureParser.AreEquivalent(first, second));

        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "Ctrl+Alt+E",
            out var third));
        Assert.False(HotkeyGestureParser.AreEquivalent(first, third));

        // 不同语法域的按键不会互相判等：OCR 的 F8 与文档的 Ctrl+Alt+8 不等价。
        Assert.True(HotkeyGestureParser.TryParse("F8", out var functionKey));
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "Ctrl+Alt+8",
            out var digit));
        Assert.False(HotkeyGestureParser.AreEquivalent(functionKey, digit));
    }

    [Fact]
    public void AreEquivalent_TreatsNullAsNotEquivalent()
    {
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "Ctrl+Alt+D",
            out var gesture));
        Assert.False(HotkeyGestureParser.AreEquivalent(gesture, null));
        Assert.False(HotkeyGestureParser.AreEquivalent(null, null));
    }

    [Fact]
    public void Normalize_MapsEquivalentSpellingsToOneKey()
    {
        Assert.Equal(
            HotkeyGestureParser.Normalize("Ctrl+Alt+D"),
            HotkeyGestureParser.Normalize("alt+ctrl+d"));
        Assert.NotEqual(
            HotkeyGestureParser.Normalize("Ctrl+Alt+D"),
            HotkeyGestureParser.Normalize("Ctrl+Alt+E"));
        Assert.Equal(string.Empty, HotkeyGestureParser.Normalize("D"));
        Assert.Equal(string.Empty, HotkeyGestureParser.Normalize(null));
    }

    [Fact]
    public void DefaultDocumentHotkeyConstants_ParseAndFormatConsistently()
    {
        Assert.True(HotkeyGestureParser.TryParseDocumentHotkey(
            "Ctrl+Alt+D",
            out var gesture));
        Assert.Equal("Ctrl+Alt+D", HotkeyGestureParser.Format(gesture!));
    }
}
