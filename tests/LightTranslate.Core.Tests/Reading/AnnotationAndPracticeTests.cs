using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Vocabulary;

namespace LightTranslate.Core.Tests.Reading;

public sealed class AnnotationAndPracticeTests
{
    [Fact]
    public void SheetWithNoTextStillHasAPrivateNoteAnchor()
    {
        var page = new DocumentPageInfo(1, new ScreenRect(0, 0, 612, 792)) { HasTextLayer = false };
        var layout = new DocumentLayout { Pages = [page], Kind = DocumentKind.Pdf };
        var reader = ReadingGuide.EnsureReadablePages(layout);
        var anchor = Assert.Single(ReadingGuide.VisibleBlocks(reader));
        Assert.Equal(page.MediaBox, anchor.Rect);
        Assert.False(ReadingGuide.CanTranslate(anchor));
        Assert.Empty(layout.Blocks);
        Assert.Same(reader, ReadingGuide.EnsureReadablePages(reader));
    }

    [Fact]
    public void ReverseDrag_AndOutOfPageCoordinates_AreClipped()
    {
        var page = new DocumentPageInfo(2, new ScreenRect(0, 0, 600, 800));
        var area = PageAnnotationPolicy.Between(new ScreenPoint(650, 350), new ScreenPoint(-5, 55), page);
        Assert.Equal(new ScreenRect(0, 55, 600, 295), area);
    }

    [Fact]
    public void HitTest_PrefersFigureToLabels_AndPreservesInlineMathBounds()
    {
        var text = ReadingSnapshot.Example().Layout.Blocks.First() with
        {
            Kind = DocumentBlockKind.Body, Rect = new ScreenRect(48, 100, 260, 120),
            Spans = [new("x", new(50, 104, 9, 11), DocumentSpanKind.InlineFormula)]
        };
        var figure = text with { Kind = DocumentBlockKind.Figure, Text = "", Rect = new ScreenRect(30, 76, 330, 200) };
        Assert.Equal(figure, PageAnnotationPolicy.At([text, figure], new(52, 108)));
        Assert.Equal("x", PageAnnotationPolicy.InlineAt(text, new(53, 109))?.Text);
        Assert.Null(PageAnnotationPolicy.InlineAt(text, new(90, 115)));
    }

    [Fact]
    public void AnkiExport_HasTwoPlainFieldsAndPracticeRequeues()
    {
        var now = DateTimeOffset.UtcNow;
        VocabularyEntry[] words = [
            new(Guid.NewGuid(), "confidence\tinterval", "置信\n区间", "名词", "", now, now),
            new(Guid.NewGuid(), "recall", "召回率", "名词", "", now, now)
        ];
        var export = VocabularyPractice.ExportForAnki(words);
        var lines = export.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("#separator:tab", lines[0]);
        Assert.Equal("#html:false", lines[1]);
        Assert.Equal(4, lines.Length);
        Assert.All(lines.Skip(2), line => Assert.Equal(2, line.Split('\t').Length));
        var session = new VocabularyPractice(words);
        session.Rate(true);
        Assert.Equal(words[0], session.Current);
        session.Reveal();
        session.Rate(false);
        Assert.Equal(words[1], session.Current);
        session.Reveal();
        session.Rate(true);
        Assert.Equal(words[0], session.Current);
        Assert.Equal(1, session.Learned);
        Assert.Equal(1, session.Repeated);
    }
}
