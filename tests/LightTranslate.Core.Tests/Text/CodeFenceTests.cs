using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Text;

public sealed class CodeFenceTests
{
    [Fact]
    public void Strip_NoFence_ReturnsTrimmedContent()
    {
        Assert.Equal(
            "{\"a\":1}",
            CodeFence.Strip("  {\"a\":1}  "));
    }

    [Theory]
    [InlineData("```json\n{\"a\":1}\n```")]
    [InlineData("```latex\nx^2\n```")]
    [InlineData("```\nx^2\n```")]
    public void Strip_OuterFence_RemovesOnlyTheFence(string content)
    {
        var result = CodeFence.Strip(content);

        Assert.DoesNotContain("```", result, StringComparison.Ordinal);
    }

    [Fact]
    public void Strip_FenceWithoutLanguage_KeepsBodyIntact()
    {
        Assert.Equal(
            "x^2 + y^2",
            CodeFence.Strip("```\nx^2 + y^2\n```"));
    }

    [Fact]
    public void Strip_MultiLineBody_PreservesInnerNewlines()
    {
        var result = CodeFence.Strip("```\nline1\nline2\n```");

        Assert.Equal("line1\nline2", result);
    }

    [Fact]
    public void Strip_OpeningFenceOnly_ReturnsInputUnchanged()
    {
        // 没有闭合围栏时不做任何剥离，否则会把正文整段吃掉。
        Assert.Equal(
            "```\nx^2",
            CodeFence.Strip("```\nx^2"));
    }

    [Fact]
    public void Strip_EmptyOrNull_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, CodeFence.Strip(null));
        Assert.Equal(string.Empty, CodeFence.Strip("   "));
        Assert.Equal(string.Empty, CodeFence.Strip(string.Empty));
    }

    [Fact]
    public void Strip_BackticksInsideBody_NotTreatedAsFence()
    {
        // 反引号出现在正文中段（例如行内代码）时不构成最外层围栏。
        Assert.Equal(
            "use `code` here",
            CodeFence.Strip("use `code` here"));
    }
}
