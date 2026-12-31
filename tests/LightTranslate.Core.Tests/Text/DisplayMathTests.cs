using LightTranslate.Core.Text;

namespace LightTranslate.Core.Tests.Text;

public sealed class DisplayMathTests
{
    [Theory]
    [InlineData(@"令 \(a+b\) 为和。", MathTextKind.InlineMath, "a+b")]
    [InlineData(@"模型返回 \\(\\frac{x}{2}\\) 。", MathTextKind.InlineMath, @"\frac{x}{2}")]
    [InlineData(@"结果 \\[\\sqrt{a}\\] 。", MathTextKind.DisplayMath, @"\sqrt{a}")]
    [InlineData("分式\n```math\n\\frac{x}{2}\n```\n下一段。", MathTextKind.DisplayMath, @"\frac{x}{2}")]
    [InlineData("~~~latex\r\n$$a=b$$\r\n~~~", MathTextKind.DisplayMath, "a=b")]
    [InlineData(@"\begin{aligned}p&=a\\q&=b\end{aligned}", MathTextKind.DisplayMath, @"\begin{aligned}p&=a\\q&=b\end{aligned}")]
    [InlineData(@"\begin{multline}x\\y\end{multline}", MathTextKind.DisplayMath, @"\begin{multline}x\\y\end{multline}")]
    [InlineData(@"\begin{alignat*}{2}x&=y\end{alignat*}", MathTextKind.DisplayMath, @"\begin{alignat*}{2}x&=y\end{alignat*}")]
    [InlineData("\n  L = \\frac{a}{b}  \r\n", MathTextKind.DisplayMath, @"L = \frac{a}{b}")]
    [InlineData(@"\sum_{i=1}^N x_i", MathTextKind.DisplayMath, @"\sum_{i=1}^N x_i")]
    [InlineData(@"$ x + y $", MathTextKind.InlineMath, "x + y")]
    [InlineData(@"$ \text{召回率} = \frac{TP}{TP+FN} $", MathTextKind.InlineMath, @"\text{召回率} = \frac{TP}{TP+FN}")]
    public void RendersKnownVariantsWithoutChangingSource(string input, MathTextKind kind, string content)
    {
        var parts = MathTextParser.ParseForDisplay(input);
        var math = Assert.Single(parts.Where(p => p.Kind != MathTextKind.Text));
        Assert.Equal(kind, math.Kind);
        Assert.Equal(content, math.Content);
        Assert.Equal(input, string.Concat(parts.Select(p => p.Source)));
    }

    [Theory]
    [InlineData("价格为 $5 到 $10。")]
    [InlineData(@"报价 \$20 或 \$25。")]
    [InlineData("代码 `$value$` 不渲染")]
    [InlineData("```python\nx = '$value$'\n```")]
    [InlineData("```math\nx^2")]
    [InlineData("```latex\n\\documentclass{article}\n```")]
    [InlineData(@"See \frac{A}{B} in the documentation.")]
    [InlineData(@"C:\models\frac{formula\example.png")]
    [InlineData(@"\frac{TP}{TP+")]
    [InlineData("$$\n\\frac{a}{b}\n")]
    [InlineData(@"\begin{equation}abc")]
    [InlineData(@"\begin{document}\end{document}")]
    [InlineData("费用 $ 100 - 200 $")]
    [InlineData(@"反斜线 \\ 是路径的一部分。")]
    public void LeavesCodeCurrencyProseAndUnfinishedInputAlone(string input)
    {
        var output = MathTextParser.ParseForDisplay(input);
        Assert.All(output, p => Assert.Equal(MathTextKind.Text, p.Kind));
        Assert.Equal(input, string.Concat(output.Select(p => p.Source)));
    }

    [Fact]
    public void DisplayConvenienceDoesNotAffectProtectionOrModelTokens()
    {
        const string text = "参数如下。\r\n\\frac{a}{b}\r\n~~~math\n\\sqrt{x}\n~~~";
        Assert.Single(MathTextParser.Parse(text));
        Assert.Equal(2, MathTextParser.ParseForDisplay("参数如下。\r\n\\frac{a}{b}\r\n").Count(p => p.Kind != MathTextKind.Text) +
            MathTextParser.ParseForDisplay("~~~math\n\\sqrt{x}\n~~~").Count(p => p.Kind != MathTextKind.Text));
    }

    [Fact]
    public void PartialStreamingRoundTripsEveryPrefixIncludingEscapedMath()
    {
        const string text = "A $x_1$，\\\\(\\\\alpha + y\\\\)\\n\\[\\sqrt{x}\\]\r\n" +
            "\\begin{aligned}x &= 1 \\\\y &=2\\end{aligned}\n```math\n\\frac{1}{2}\n```";
        for (var length = 0; length <= text.Length; length++)
        {
            var prefix = text[..length];
            var parsed = MathTextParser.ParseForDisplay(prefix);
            Assert.Equal(prefix, string.Concat(parsed.Select(p => p.Source)));
        }
    }

    [Fact]
    public void ParserHandlesNoisyInputAndRetainsEveryCodeUnit()
    {
        var random = new Random(8452);
        string[] tokens = ["\\", "$", "x", "\n", "\r\n", "{}", "🇨🇳", "`", "~~", "中文", " ",
            "\\frac{1}{2}", "\\(a\\)", "\\[", "\\begin{align}", "```math\n", "a_0"];
        for (var trial = 0; trial < 800; trial++)
        {
            var sample = string.Concat(Enumerable.Range(0, random.Next(1, 60)).Select(_ => tokens[random.Next(tokens.Length)]));
            var result = MathTextParser.ParseForDisplay(sample);
            Assert.Equal(sample, string.Concat(result.Select(p => p.Source)));
        }
    }
}
