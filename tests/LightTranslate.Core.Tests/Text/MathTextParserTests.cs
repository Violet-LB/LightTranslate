using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Text;

public sealed class MathTextParserTests
{
    [Theory]
    [InlineData("变量 $ x_i $。")]
    [InlineData("变量 $ x $。")]
    [InlineData("结果 $\\frac{L}{2}\n+ x_i$。")]
    public void Parse_AllowsWhitespaceInsideDelimitedMath(string input)
    {
        var parts = MathTextParser.Parse(input);
        Assert.Single(parts.Where(part => part.Kind == MathTextKind.InlineMath));
        Assert.Equal(input, string.Concat(parts.Select(part => part.Source)));
    }

    [Fact]
    public void Parse_PreservesMixedTextAndFormulaSource()
    {
        const string input = "设 $x_i$ 为样本。\n\n$$\\frac{x_i}{2}$$\n得到 \\(y^2\\) 与 \\[z_1\\]。";
        var parts = MathTextParser.Parse(input);
        Assert.Equal(input, string.Concat(parts.Select(part => part.Source)));
        Assert.Equal(2, parts.Count(part => part.Kind == MathTextKind.InlineMath));
        Assert.Equal(2, parts.Count(part => part.Kind == MathTextKind.DisplayMath));
        Assert.Contains(parts, part => part.Content == @"\frac{x_i}{2}");
    }

    [Theory]
    [InlineData("价格 $5 和 $10。")]
    [InlineData("价格 $5-$10。")]
    [InlineData(@"转义 \$x\$ 不是公式。")]
    [InlineData("`$x$` 是代码。")]
    [InlineData("```python\nx = '$value$'\n```")]
    [InlineData("~~~\n$x$\n~~~")]
    [InlineData("流式未完成 $$\\frac{x}{")]
    [InlineData("流式未完成 $x_i")]
    [InlineData(@"未完成 \(x_i")]
    public void Parse_LeavesCurrencyCodeAndIncompleteFormulasIntact(string input)
    {
        var parts = MathTextParser.Parse(input);
        Assert.All(parts, part => Assert.Equal(MathTextKind.Text, part.Kind));
        Assert.Equal(input, string.Concat(parts.Select(part => part.Source)));
    }

    [Fact]
    public void Parse_AllowsAdjacentMathAndEscapesInsideMath()
    {
        const string input = @"$x$$y$，$\text{cost: \$5}$";
        var parts = MathTextParser.Parse(input);
        Assert.Equal(3, parts.Count(part => part.Kind == MathTextKind.InlineMath));
        Assert.Equal(input, string.Concat(parts.Select(part => part.Source)));
    }
}
