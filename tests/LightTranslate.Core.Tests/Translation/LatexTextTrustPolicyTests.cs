using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class LatexTextTrustPolicyTests
{
    [Theory]
    [InlineData("Gi = fo(xi)")]
    [InlineData("G_i = f_0(x_i)")]
    [InlineData("y_i = f(x_i)")]
    [InlineData("E = mc2")]
    [InlineData("a + b = c")]
    public void ContainsProseWord_FormulaFragment_ReturnsFalse(
        string text) =>
        Assert.False(LatexTextTrustPolicy.ContainsProseWord(text));

    [Theory]
    [InlineData("α + β = γ")]
    [InlineData("∑ ∫")]
    [InlineData("3 + 4 = 7")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void ContainsProseWord_NoAsciiProse_ReturnsFalse(
        string? text) =>
        Assert.False(LatexTextTrustPolicy.ContainsProseWord(text));

    [Fact]
    public void ContainsProseWord_EnglishSentence_ReturnsTrue() =>
        Assert.True(LatexTextTrustPolicy.ContainsProseWord(
            "During the generation of step s_i, the model maintains state."));

    [Fact]
    public void ContainsProseWord_ExactlyThreeLetters_ReturnsTrue() =>
        Assert.True(LatexTextTrustPolicy.ContainsProseWord("cos"));

    [Fact]
    public void ContainsProseWord_TwoLetterWordsOnly_ReturnsFalse() =>
        Assert.False(LatexTextTrustPolicy.ContainsProseWord("in on at to"));

    [Fact]
    public void ContainsProseWord_WordFollowedByPunctuation_ReturnsTrue() =>
        Assert.True(LatexTextTrustPolicy.ContainsProseWord("see Fig.3"));

    [Fact]
    public void ContainsProseWord_ThreeLetterGarbage_ReturnsTrue_KnownLimitation() =>
        // 已知漏网：识别错误恰好产出长度足够的字母串时判不出来。加阈值去追
        // 会把真实散文误判成公式垃圾，而那个方向的代价更大，所以故意接受。
        Assert.True(LatexTextTrustPolicy.ContainsProseWord("Gii = foo(xi)"));
}
