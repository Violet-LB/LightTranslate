using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class ScientificTextTests
{
    [Fact]
    public void Protect_RoundTripsMathCodeCurrencyAndCollision()
    {
        const string source = @"Use $x_i$ and `foo($a$)` to derive \(\sqrt{x_i}\), price $25. [[QY0]]";
        var protectedText = ProtectedDocumentText.Prepare(source);
        Assert.True(protectedText.IsProtected);
        Assert.DoesNotContain("foo", protectedText.Value);
        Assert.DoesNotContain("sqrt", protectedText.Value);
        Assert.Contains("$25", protectedText.Value);
        Assert.True(protectedText.TryRestore(protectedText.Value, out var result));
        Assert.Equal(source, result);
    }

    [Theory]
    [InlineData("只有 [[QY0]]")]
    [InlineData("重复 [[QY0]] 和 [[QY0]]")]
    [InlineData("乱序 [[QY1]] 和 [[QY0]]")]
    [InlineData("多出 [[QY0]] 与 [[QY1]] 以及 [[QY2]]")]
    public void Protect_NeverMisalignsMissingDuplicatedOrReorderedFormulas(string bad)
    {
        var prepared = ProtectedDocumentText.Prepare("Evaluate $a$ plus $b$.");
        Assert.False(prepared.TryRestore(bad, out _));
    }

    [Fact]
    public void TranslationOnly_UsesOneHeadingAndPreservesUntranslatedCaption()
    {
        var doc = ReadingSnapshot.FromText("# Sample\n\n![image](f.png)\nFigure 1. Caption.\n", "test").Layout;
        doc = doc.WithBlocks([doc.Blocks[0] with { Translation = "示例", Status = DocumentBlockStatus.Done }]);
        var md = MarkdownDocumentWriter.Write(doc, DocumentExportContent.TranslationOnly);
        Assert.StartsWith("# 示例\n", md);
        Assert.DoesNotContain("Sample", md);
        Assert.Contains("Figure 1. Caption.", md);
    }

    [Fact]
    public void Indentation_RequiresClosingPunctuationAndFollowingAlignment()
    {
        var lines = new[] { Line("Long", 0), Line("sentence.", 0),
            Line("A new paragraph", 12), Line("here.", 0) };
        Assert.Equal([2], ParagraphBoundaryPolicy.Starts(lines));
        lines[1] = Line("et al.", 0);
        Assert.Empty(ParagraphBoundaryPolicy.Starts(lines));
        lines[1] = Line("unfin-", 0);
        Assert.Empty(ParagraphBoundaryPolicy.Starts(lines));
        lines[1] = Line("sentence.", 0);
        lines[0] = Line("Figure 2. Long", 0);
        Assert.Empty(ParagraphBoundaryPolicy.Starts(lines));
    }

    [Fact]
    public void ReadingFlow_OmitsEmbeddedLabelsOnlyInTheirOwnPage()
    {
        var demo = ReadingSnapshot.Example().Layout;
        var figure = demo.Blocks[0] with { Id = "fig", Kind = DocumentBlockKind.Figure,
            Text = "", Rect = new ScreenRect(12, 33, 200, 180) };
        var label = figure with { Id = "label", Text = "axis title", Rect = new ScreenRect(25, 66, 100, 15) };
        var second = label with { Id = "other", PageNumber = 2 };
        var layout = demo with { Kind = DocumentKind.Pdf, Blocks = [figure, label, second] };
        Assert.Equal(["fig", "other"], ReadingGuide.VisibleBlocks(layout).Select(b => b.Id));
        Assert.Equal(3, layout.Blocks.Count);
    }

    private static DocumentTextLine Line(string text, double x) =>
        new(1, text, new ScreenRect(x, 0, 230 - x, 12), new DocumentBlockStyle(10), []);
}
