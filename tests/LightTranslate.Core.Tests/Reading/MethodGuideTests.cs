using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class MethodGuideTests
{
    private static DocumentBlock B(int order, DocumentBlockKind kind, string text, int page = 1,
        int x = 30, int y = 100, int width = 490, int height = 30) => new()
        {
            Id = $"block-{order}",
            ReadingOrder = order,
            PageNumber = page,
            Kind = kind,
            Text = text,
            Rect = new ScreenRect(x, y, width, height)
        };

    private static DocumentLayout Sample() => new()
    {
        Blocks =
        [
            B(1, DocumentBlockKind.Abstract, "Existing approaches struggle with missing notes.") with
            { Translation = "已有方法难以处理缺失的记录。" },
            B(2, DocumentBlockKind.Figure, "", 1, 35, 190, 470, 90),
            B(3, DocumentBlockKind.FigureCaption, "Figure 1. Accuracy comparison on the test set.", 1, 30, 287),
            B(4, DocumentBlockKind.Figure, "", 3, 25, 90, 510, 220),
            B(5, DocumentBlockKind.FigureCaption, "Fig. 2. Overview of the proposed retrieval pipeline.", 3, 20, 322, 520),
            B(6, DocumentBlockKind.Heading, "3 Methods", 3),
            B(7, DocumentBlockKind.Body, "Given a sentence, the input is a sequence of token IDs.", 3),
            B(8, DocumentBlockKind.Body, "As shown in Figure 2, our encoder combines the sentence and its context.", 3),
            B(9, DocumentBlockKind.Body, "We train with a contrastive loss but remove the training head at inference.", 4),
            B(10, DocumentBlockKind.Body, "The decoder outputs a ranked list of the closest matches.", 4),
            B(11, DocumentBlockKind.Heading, "4 Evaluation", 5),
            B(12, DocumentBlockKind.Body, "An ablation study compares retrieval accuracy against two baselines.", 5),
            B(13, DocumentBlockKind.Heading, "Limitations", 6),
            B(14, DocumentBlockKind.Body, "The evaluation only covers English and may not generalize.", 6),
            B(15, DocumentBlockKind.Heading, "References", 7),
            B(16, DocumentBlockKind.Heading, "9 Other Methods", 8),
            B(17, DocumentBlockKind.Body, "An unrelated reference claims its encoder has an excellent output.", 9)
        ]
    };

    [Fact]
    public void PrefersTheMethodFigureAndKeepsSourcesTraceable()
    {
        var layout = Sample();
        var choice = MethodGuide.Figures(layout).First();
        Assert.Equal("图 2", choice.Label);
        Assert.Equal("block-4", choice.Graphic?.Id);
        var label = new DiagramLabel(1, "encoder", new(.1, .1, .2, .1));
        var map = MethodGuide.Build(layout, choice, [label]);
        Assert.InRange(map.Sources.Count, 6, 12);
        Assert.Contains(map.Sources, s => s.BlockId == "block-8" && s.Kind == "正文提图");
        Assert.DoesNotContain(map.Sources, s => s.Page >= 7);
        Assert.Equal(6, map.Local.Steps.Count);
        Assert.Contains(map.Local.Steps, s => s.Title == "输入" && s.Source?.BlockId == "block-7");
        Assert.Contains(map.Local.Steps, s => s.Title == "核心方法" && s.Label == label);
        Assert.Contains(map.Local.Steps, s => s.Title == "训练与使用" && s.Source?.BlockId == "block-9");
        Assert.Contains(map.Local.Steps, s => s.Title == "输出" && s.Source?.BlockId == "block-10");
        Assert.Contains(map.Local.Steps, s => s.Title == "验证" && s.Source?.BlockId == "block-12");
        Assert.Contains("缺失", map.Local.Steps[0].Answer);
        Assert.Equal("block-8", map.Related(label).First().BlockId);
        Assert.All(map.Local.Steps, s => Assert.Contains(s.Quote, layout.Blocks.Single(b => b.Id == s.Source!.BlockId).Text));
        Assert.Contains("第 3 页", map.Local.ForNote(choice.Label));
    }

    [Fact]
    public void PersonalNotesCanStandAloneAndDoNotDuplicateOnRepeatedCollection()
    {
        var layout = Sample();
        var doc = ReadingSnapshot.FromText("Sample paper", "Demonstration") with { Layout = layout };
        var guide = MethodGuide.Build(layout, MethodGuide.Figures(layout)[0], []);
        var book = new MethodNotebook("Demonstration", Guid.NewGuid());
        var step = guide.Local.Steps[0];
        Assert.False(book.Write(guide, step, "", null, [1, 2]));
        Assert.Empty(book.Book.Items);
        Assert.True(book.Write(guide, step, "我的话", new([2], [3]), [1, 2]));
        Assert.Equal(2, book.Book.Items.Count);
        var identity = book.Find(guide, step)!.Id;
        Assert.True(book.Write(guide, step, "修正解释", new([2], [3]), [1, 2]));
        Assert.Equal(identity, book.Find(guide, step)!.Id);
        Assert.Equal(1, book.Collect(guide, guide.Local, [1, 2], doc));
        Assert.Equal(0, book.Collect(guide, guide.Local, [1, 2], doc));
        Assert.Equal("修正解释", book.Find(guide, step)!.Body);
        Assert.Single(book.Book.Items, i => i.Image != null);
        Assert.Single(book.Book.Items, i => i.Ink != null);
    }

    [Fact]
    public void RestoringAGuideNeverReusesAnUnmatchedQuoteOrAChangedDiagramNode()
    {
        var original = Sample();
        var figure = MethodGuide.Figures(original).First();
        var node = new DiagramLabel(2, "encoder", new(.1, .2, .3, .1));
        var guide = MethodGuide.Build(original, figure, [node]);
        var source = guide.Sources.Single(s => s.BlockId == "block-8");
        var lesson = new MethodLesson("提要", [new("编码", "输入？", "处理过程",
            source, "our encoder", node)], Generated: true);
        var archived = MethodArchive.Capture(lesson, "编码");
        Assert.NotNull(archived.Restore(guide)!.Steps[0].Source);
        var different = original with
        {
            Blocks = original.Blocks.Select(block => block.Id == source.BlockId
                ? block with { Text = "This passage was revised." } : block).ToArray()
        };
        var current = MethodGuide.Build(different, figure, [node with { Text = "decoder" }]);
        var step = archived.Restore(current)!.Steps[0];
        Assert.Null(step.Source);
        Assert.Empty(step.Quote);
        Assert.Null(step.Label);
    }

    [Fact]
    public void PairsTwoColumnsIndependentlyAndDoesNotInventAnImage()
    {
        var layout = new DocumentLayout
        {
            Blocks =
            [
                B(1, DocumentBlockKind.Figure, "", 1, 15, 90, 225, 120),
                B(2, DocumentBlockKind.Figure, "", 1, 320, 90, 225, 120),
                B(3, DocumentBlockKind.FigureCaption, "图 2 训练流程", 1, 325, 219, 214),
                B(4, DocumentBlockKind.FigureCaption, "图 1 输入", 1, 20, 219, 219),
                B(5, DocumentBlockKind.FigureCaption, "图 3 只有图注", 2)
            ]
        };
        var choices = MethodGuide.Figures(layout);
        Assert.Equal("block-2", choices.Single(f => f.Label == "图 2").Id);
        Assert.Equal("block-1", choices.Single(f => f.Label == "图 1").Id);
        Assert.Null(choices.Single(f => f.Label == "图 3").Graphic);
    }

    [Fact]
    public void AProofHasConditionsAndDerivationsEvenWithoutAFigure()
    {
        var document = new DocumentLayout
        {
            Blocks =
            [
                B(1, DocumentBlockKind.Abstract, "We investigate a simple weighted average."),
                B(2, DocumentBlockKind.Heading, "1 Basic assumptions"),
                B(3, DocumentBlockKind.Body, "Assume that all weights are nonnegative."),
                B(4, DocumentBlockKind.Heading, "2 Proof"),
                B(5, DocumentBlockKind.Body, "By definition we can expand the sum."),
                B(6, DocumentBlockKind.Formula, "x = a + b"),
                B(7, DocumentBlockKind.Body, "Therefore the result is in the stated range."),
                B(8, DocumentBlockKind.Body, "The bound fails when negative weights are used.")
            ]
        };
        var guide = MethodGuide.Build(document, null, []);
        Assert.Contains(guide.Local.Steps, s => s.Title == "条件" && s.Source?.BlockId == "block-3");
        Assert.Contains(guide.Local.Steps, s => s.Title == "公式与符号" && s.Quote == "x = a + b");
        Assert.Contains(guide.Local.Steps, s => s.Title == "关键推导" && s.Source?.BlockId == "block-5");
        Assert.Contains(guide.Local.Steps, s => s.Title == "适用边界" && s.Source?.BlockId == "block-8");
        Assert.DoesNotContain(guide.Local.Steps, s => s.Title == "训练与使用");
    }

    [Fact]
    public void StructuredEssayUsesActualSectionNamesAndIgnoresAnAppendixProof()
    {
        var layout = new DocumentLayout
        {
            Blocks =
            [
                B(1, DocumentBlockKind.Heading, "1 Urban parks"),
                B(2, DocumentBlockKind.Body, "Public gardens vary in size and location."),
                B(3, DocumentBlockKind.Heading, "2 Pocket gardens"),
                B(4, DocumentBlockKind.Body, "Pocket gardens occupy small urban lots."),
                B(5, DocumentBlockKind.Heading, "References"),
                B(6, DocumentBlockKind.Heading, "Appendix: proof"),
                B(7, DocumentBlockKind.Body, "Assume the following situation.")
            ]
        };
        var steps = MethodGuide.Build(layout, null, []).Local.Steps;
        Assert.Equal(2, steps.Count);
        Assert.Contains("Urban parks", steps[0].Title);
        Assert.Contains("Pocket gardens", steps[1].Title);
        Assert.DoesNotContain(steps, s => s.Title == "条件");
    }

    [Fact]
    public void MissingEvidenceAndCancelledWorkHaveExplicitOutcomes()
    {
        var doc = new DocumentLayout();
        var empty = MethodGuide.Build(doc, null, []);
        Assert.Empty(empty.Sources);
        Assert.All(empty.Local.Steps, step => { Assert.Null(step.Source); Assert.Empty(step.Quote); });
        Assert.Throws<OperationCanceledException>(() => MethodGuide.Build(Sample(), null, [], new(true)));
    }

    [Fact]
    public void LabelsUseActualFigureCoordinatesAndSplitWideNodeGaps()
    {
        var glyphs = new[]
        {
            new PdfGlyph("outside", new(10, 70, 32, 10), WordStart: true),
            new PdfGlyph("Cross", new(65, 70, 30, 10), WordStart: true),
            new PdfGlyph("attention", new(99, 70, 44, 10), true, true),
            new PdfGlyph("Decoder", new(182, 70, 38, 10), true, true)
        };
        var layer = new PdfTextLayer([new(new(10, 70, 220, 10), glyphs, 0, 0)]);
        var labels = DiagramLabel.FromPage(layer, new(60, 45, 200, 100));
        Assert.Equal(["Cross attention", "Decoder"], labels.Select(l => l.Text));
        Assert.Equal(.025, labels[0].Box.Left, 6);
        Assert.Equal(.25, labels[1].Box.Top, 6);
        Assert.Equal(.8, labels[1].Box.Right, 6);
    }
}
