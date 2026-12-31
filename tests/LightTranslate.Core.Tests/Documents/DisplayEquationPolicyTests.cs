using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

public sealed class DisplayEquationPolicyTests
{
    private static DocumentTextLine Line(string text, double x, double y, double width = 380,
        bool mono = false) => new(4, text, new ScreenRect(x, y, width, 7),
        DocumentBlockStyle.Empty with { FontSize = 10, Monospace = mono }, []);

    [Fact]
    public void NumeratorAndDenominatorStayWithNumberedExpression()
    {
        DocumentTextLine[] source =
        [
            Line("The following relation holds.", 100, 80),
            Line("P", 250, 101, 12),
            Line("Recall =   (1)", 175, 109, 325),
            Line("P + N", 239, 117, 31),
            Line("In this section we distinguish the two cases.", 100, 138),
            Line("The first one contains both groups.", 100, 149)
        ];
        var result = DisplayEquationPolicy.Separate(source).ToArray();
        Assert.Equal([1, 3, 2], result.Select(s => s.Length).ToArray());
        Assert.Equal(source, result.SelectMany(x => x));
    }

    [Theory]
    [InlineData("z = x + y (1)")]
    [InlineData("z ≈ f(x) (A.2)")]
    [InlineData("z ≤ 1 (3.2b)")]
    [InlineData("p ∝ q ( 5 )")]
    public void DisplayAtTheStartOfANewParagraphCanBeSeparated(string formula)
    {
        var result = DisplayEquationPolicy.Separate([
            Line(formula, 209, 71, 300), Line("The next sentence has to be translated.", 105, 90)
        ]).ToArray();
        Assert.Equal(2, result.Length);
        Assert.Equal(formula, result[0].Single().Text);
    }

    [Theory]
    [InlineData("Average response time was 0.3, p = 0.05 (1)")]
    [InlineData("Figure 2. m = 3 (1)")]
    [InlineData("Table 3: n = 12 (1)")]
    [InlineData("The first group had n = 12 cases.")]
    [InlineData("两组数据的差异为 p = 0.05 (1)")]
    [InlineData("Method A compared with method B (1)")]
    [InlineData("x = 2 followed by prose (2) and more")]
    public void LeavesCaptionsSentencesAndReferencesTogether(string line)
    {
        var source = new[] { Line(line, 152, 40), Line("Then more details follow.", 99, 59) };
        Assert.Same(source, Assert.Single(DisplayEquationPolicy.Separate(source)));
    }

    [Fact]
    public void SameIndentAndSpacingDoNotWarrantSplittingANumberedLine()
    {
        var source = new[] { Line("a = b (2)", 50, 30), Line("Additional prose", 50, 41) };
        Assert.Single(DisplayEquationPolicy.Separate(source));
        Assert.Single(DisplayEquationPolicy.Separate([
            Line("x = y (1)", 200, 30, mono: true), Line("return x", 50, 60, mono: true)
        ]));
    }

    [Fact]
    public void ConsecutiveEquationsKeepTheirReadingOrderAndLabels()
    {
        var source = new[]
        {
            Line("The objective has two terms.", 70, 10), Line("x = a (1)", 130, 32),
            Line("y = b (2)", 130, 52), Line("We compare them.", 70, 75)
        };
        var groups = DisplayEquationPolicy.Separate(source).ToArray();
        Assert.Equal(4, groups.Length);
        Assert.Equal(source, groups.SelectMany(g => g));
    }
}
