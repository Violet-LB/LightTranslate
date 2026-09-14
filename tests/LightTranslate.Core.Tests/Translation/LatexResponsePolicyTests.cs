using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class LatexResponsePolicyTests
{
    [Fact]
    public void Normalize_CrLf_BecomesLf()
    {
        Assert.Equal(
            "line1\nline2",
            LatexResponsePolicy.Normalize("line1\r\nline2"));
    }

    [Fact]
    public void Normalize_CodeFence_IsStripped()
    {
        var result = LatexResponsePolicy.Normalize(
            "```latex\n质能关系为 $E = mc^2$。\n```");

        Assert.Equal("质能关系为 $E = mc^2$。", result);
    }

    [Fact]
    public void Normalize_Null_ReturnsEmpty()
    {
        Assert.Equal(
            string.Empty,
            LatexResponsePolicy.Normalize(null));
    }

    [Theory]
    [InlineData("$x^2$", true)]
    [InlineData("  ", false)]
    [InlineData("", false)]
    [InlineData("\n\n", false)]
    [InlineData(null, false)]
    public void IsUsable_BlankContent_IsRejected(
        string? normalized,
        bool expected)
    {
        Assert.Equal(
            expected,
            LatexResponsePolicy.IsUsable(normalized));
    }
}
