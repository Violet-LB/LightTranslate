using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class PdfTextLayerTests
{
    private static PdfLine Row(string text, double x=10, double y=10,int p=0,int col=0)
    {
        var letters = text.Select((c,i)=>(c,i)).Where(t=>t.c!=' ')
            .Select(t=>new PdfGlyph(t.c.ToString(),new ScreenRect(x+t.i*6,y,5,9),
                t.i>0 && text[t.i-1]==' ')).ToArray();
        return new PdfLine(new(x,y,text.Length*6-1,9),letters,p,col);
    }

    [Fact]
    public void SelectionEdgesTrackRealGlyphsAfterColumnAndWhitespaceFiltering()
    {
        var layer = new PdfTextLayer([Row("End"), Row("Skip", col: 1), Row("Left", y: 24), Row("Next", y: 38)]);
        var selection = layer.Select(new(3, 0), new(0, 3))!;
        Assert.Equal("Left", selection.Text);
        Assert.Equal(new PdfCaret(2, 0), selection.Start);
        Assert.Equal(new PdfCaret(2, 4), selection.End);
        Assert.Equal(new PdfCaret(0, 2), layer.Step(selection.Start, false));
        Assert.Equal(new PdfCaret(3, 1), layer.Step(selection.End, true));
        Assert.Equal(new PdfCaret(0, 2), layer.Step(new(2, 2), false, byLine: true));
        Assert.Equal(new PdfCaret(2, 2), layer.Step(new(0, 2), true, byLine: true));
        Assert.Equal(new PdfCaret(0, 0), layer.Step(new(0, 0), false));
        Assert.Equal(new PdfCaret(3, 4), layer.Step(new(3, 4), true));
    }

    [Fact]
    public void ShiftStepsDoNotSplitUnicodeOrPdfLigatures()
    {
        var line = Row("XYZ");
        line.Glyphs[0] = line.Glyphs[0] with { Text = "fi" };
        line.Glyphs[1] = line.Glyphs[1] with { Text = "𠮷" };
        var layer = new PdfTextLayer([line]);
        var end = new PdfCaret(0, 2);
        Assert.Equal("fi𠮷", layer.Select(new(0, 0), end)?.Text);
        Assert.Equal("fi", layer.Select(new(0, 0), layer.Step(end, false))?.Text);
        Assert.Equal("𠮷", layer.Select(end, layer.Step(end, false))?.Text);
    }

    [Fact]
    public void LegacyCombinedBlockCanBeNarrowedWithoutModifyingTheDocument()
    {
        var block = new ScreenRect(10, 10, 212, 56);
        var rows = new[]
        {
            Row("First"), Row("Right", 152, col: 1), Row("Next", y: 25), Row("Other", 152, 25, col: 1)
        };
        var layer = new PdfTextLayer(rows);
        var parts = layer.SplitBlock(block)!.Value;
        Assert.True(parts.Left.Right < parts.Right.Left);
        Assert.Equal("First Next", layer.ParagraphAt(new(13, 13), parts.Left)?.Text);
        Assert.Equal("Right Other", layer.ParagraphAt(new(155, 30), parts.Right)?.Text);
        Assert.Null(new PdfTextLayer([.. rows, Row("Caption", 90, 40, col: -1)]).SplitBlock(block));
        Assert.Null(layer.SplitBlock(parts.Left));
        Assert.Null(new PdfTextLayer([.. rows.Take(2)]).SplitBlock(block));
    }

    [Fact]
    public void DragInsideWordMayStartOrStopMidway()
    {
        var layer = new PdfTextLayer([Row("Early diagnosis")]);
        var a=layer.Hit(new(47,14))!.Value;
        var b=layer.Hit(new(75,14),a.Row)!.Value;
        Assert.Equal("diagn", layer.Select(a,b)?.Text);
        Assert.Equal("diagn", layer.Select(b,a)?.Text);
        Assert.Null(layer.Select(a,a));
        Assert.Null(layer.Hit(new(300,100)));
    }

    [Theory]
    [InlineData("model (VLMs),",8,"VLMs")]
    [InlineData("Med-VQA.",3,"Med-VQA")]
    [InlineData("x_i = 1",2,"x_i")]
    [InlineData("85.10% accuracy",1,"85.10%")]
    [InlineData("state-of-the-art,",9,"state-of-the-art")]
    [InlineData("case. Next",7,"Next")]
    [InlineData("学术论文",2,"论")]
    public void DoubleClickHonoursPunctuation(string text,int offset,string expected)
    {
        var map=new PdfTextLayer([Row(text)]);
        Assert.Equal(expected,map.WordAt(new(12+6*offset,14))?.Text);
    }

    [Fact]
    public void CrossLineSelectionIsNotTheEnclosingRectangle()
    {
        var map=new PdfTextLayer([Row("The classifi-"),Row("cation risk.",10,22),
            Row("other column",160,10,1,1)]);
        var range=map.Select(new(0,3),new(1,6))!;
        Assert.Equal("classification",range.Text);
        Assert.Equal(2,range.Lines.Length);
        Assert.True(range.Lines[0].Left>range.Lines[1].Left);
        Assert.Equal(range.Text,map.Select(new(1,6),new(0,3))?.Text);
    }

    [Fact]
    public void DoNotInterleaveColumnsOrInsertSpacesIntoChinese()
    {
        var map=new PdfTextLayer([Row("方法",10,10),Row("邻栏",160,11,1,1),Row("部分",10,22)]);
        Assert.Equal("方法部分",map.Select(new(0,0),new(2,2))?.Text);
        Assert.Equal(2,map.Hit(new(22,26),0)?.Row);
    }

    [Fact]
    public void DragPastGutterStaysInStartingColumnInBothDirections()
    {
        var map=new PdfTextLayer([Row("Alpha",10,10),Row("Beta",10,23),
            Row("Right",160,10,1,1),Row("Only",160,23,1,1)]);
        Assert.Equal(new PdfCaret(1,4),map.Hit(new(172,27),0));
        Assert.Equal(new PdfCaret(2,0),map.Hit(new(20,14),3));
        Assert.Equal("Alpha Beta",map.Select(new(0,0),map.Hit(new(180,27),0)!.Value)?.Text);
        Assert.Equal("Right Only",map.Select(new(3,4),map.Hit(new(20,14),3)!.Value)?.Text);
        Assert.Null(map.Select(new(0,0),new(3,4)));
    }

    [Fact]
    public void SelectParagraphRespectsBlockEvenWhenPdfGroupsShareOneIndex()
    {
        var map=new PdfTextLayer([Row("Heading",10,10),Row("Line",10,23),Row("two.",10,36),
            Row("Indented",20,49),Row("Other",160,23,1,1)]);
        var paragraph=map.ParagraphAt(new(15,39),new(9,22,65,24));
        Assert.Equal("Line two.",paragraph?.Text);
        Assert.Equal(2,paragraph?.Lines.Length);
    }

    [Theory]
    [InlineData("right-", "Other", "Other")]
    [InlineData("say", "’Example", "Example")]
    [InlineData("word", "%", "%")]
    public void WordBoundariesRespectPhysicalWhitespace(string first, string second, string expected)
    {
        var left = Row(first);
        var right = Row(second, left.Bounds.Right + 12);
        right.Glyphs[0] = right.Glyphs[0] with { WordStart = true };
        var row = new PdfLine(left.Bounds.Union(right.Bounds), [.. left.Glyphs, .. right.Glyphs], 0, 0);
        var layer = new PdfTextLayer([row]);
        Assert.Equal(expected, layer.WordAt(new(right.Bounds.CenterX, right.Bounds.CenterY))?.Text);
        Assert.Equal(first.TrimEnd('-'), layer.WordAt(new(left.Bounds.CenterX, left.Bounds.CenterY))?.Text);
    }

    [Fact]
    public void AGapInAnOverlappingLineMustNotConsumeARealWord()
    {
        var formula = Row("A              B", 10, 10);
        var prose = Row("visible", 40, 11);
        var layer = new PdfTextLayer([formula, prose]);
        Assert.Equal("visible", layer.WordAt(new(55, 14))?.Text);
        Assert.Null(new PdfTextLayer([formula]).Hit(new(55, 14)));
        Assert.Equal(0, layer.Hit(new(55, 14), 0)?.Row);
    }

    [Fact]
    public void MultiLineDragFindsTheSameGlyphAtBothEndsDespiteAnOverlappingFormulaGap()
    {
        var prose = Row("visible", 40, 11);
        var formula = Row("A              B", 10, 10);
        var layer = new PdfTextLayer([prose, formula, Row("following", 40, 29)]);
        var first = new ScreenPoint(53, 14);
        var last = new ScreenPoint(62, 33);
        var a = layer.Hit(first)!.Value;
        var b = layer.Hit(last)!.Value;
        Assert.Equal(new PdfCaret(0, 2), a);
        Assert.Equal(new PdfCaret(2, 4), b);
        Assert.Equal(a, layer.Hit(first, b.Row));
        Assert.Equal(b, layer.Hit(last, a.Row));
        var forward = layer.Select(a, layer.Hit(last, a.Row)!.Value)!;
        var reverse = layer.Select(b, layer.Hit(first, b.Row)!.Value)!;
        Assert.Equal(forward.Text, reverse.Text);
        Assert.Equal(forward.Lines, reverse.Lines);
    }

    [Fact]
    public void DoubleClickDoesNotAttachAdjacentPercentSignToProse()
    {
        var layer = new PdfTextLayer([Row("ratio%")]);
        Assert.Equal("ratio", layer.WordAt(new(15, 14))?.Text);
        Assert.Equal("85%", new PdfTextLayer([Row("85%")]).WordAt(new(11, 14))?.Text);
    }

    [Fact]
    public void OverlappingDiagramWordsUseTheClosestPhysicalWord()
    {
        var a = Row("Under", 10);
        var b = Row("Front", 20);
        var c = Row("Layer", 44);
        b.Glyphs[0] = b.Glyphs[0] with { WordStart = true, SpaceBefore = true };
        c.Glyphs[0] = c.Glyphs[0] with { WordStart = true, SpaceBefore = true };
        var layer = new PdfTextLayer([new(a.Bounds.Union(c.Bounds),
            [.. a.Glyphs, .. b.Glyphs, .. c.Glyphs], 0, 0)]);
        Assert.Equal("Front", layer.WordAt(new(b.Bounds.CenterX, b.Bounds.CenterY))?.Text);
        Assert.Equal("Layer", layer.WordAt(new(c.Bounds.CenterX, c.Bounds.CenterY))?.Text);
    }

    [Fact]
    public void CenterOfTallBracketOutsideNominalRowRemainsSelectable()
    {
        var upper = Row("ABC", 100, 10);
        upper.Glyphs[0] = new PdfGlyph("[", new ScreenRect(100, 8, 4, 30));
        var layer = new PdfTextLayer([upper, Row("Other", 144, 20)]);
        var at = new ScreenPoint(101, 23);
        Assert.Equal(new PdfCaret(0, 0), layer.Hit(at));
        Assert.Equal(new PdfCaret(0, 0), layer.Hit(at, 0));
        var selected = layer.Select(new(0, 0), new(0, 2))!;
        Assert.Equal("[B", selected.Text);
        Assert.True(selected.Bounds.Contains(upper.Glyphs[0].Bounds, 0));
    }

    [Fact]
    public void EndingOnLoweredDotInDiagramDoesNotCaptureNextLabel()
    {
        var first = Row("Abc.", 10, 10);
        first.Glyphs[^1] = new PdfGlyph(".", new ScreenRect(28, 18.5, 1.5, 1.5));
        var layer = new PdfTextLayer([first, Row("A      B", 10, 15)]);
        var from = new ScreenPoint(10.1, 13);
        var to = new ScreenPoint(29.4, 19);
        var a = layer.Hit(from)!.Value;
        var b = layer.Hit(to)!.Value;
        Assert.Equal(0, b.Row);
        Assert.Equal("Abc.", layer.Select(a, layer.Hit(to, a.Row)!.Value)?.Text);
        Assert.Equal("Abc.", layer.Select(b, layer.Hit(from, b.Row)!.Value)?.Text);
    }

    [Fact]
    public void AdjacentSuperscriptDoesNotChangeTheWord()
    {
        var row=Row("reports2");
        row.Glyphs[^1]=row.Glyphs[^1] with {WordStart=true};
        var layer=new PdfTextLayer([row]);
        Assert.Equal("reports",layer.WordAt(new(19,14))?.Text);
        Assert.Equal("reports2",layer.Select(new(0,0),new(0,8))?.Text);
    }

    [Fact]
    public void EmptyOrOutsidePageLeavesBoxSelectionAvailable()
    {
        Assert.Null(PdfTextLayer.Empty.Hit(new(10,20)));
        Assert.Null(PdfTextLayer.Empty.WordAt(new(0,0)));
        Assert.Null(PdfTextLayer.Empty.Select(new(0,0),new(0,1)));
        var map=new PdfTextLayer([Row("sample")]);
        Assert.Null(map.Hit(new(120,15)));
        Assert.Equal("sample",map.Select(new(0,0),map.Hit(new(120,15),0)!.Value)?.Text);
    }
}
