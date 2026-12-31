using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;

namespace LightTranslate.Infrastructure.Tests.Documents;

public sealed class PdfSelectionLayoutTests
{
    private static PdfLine Row(int y, int column, params (int X, string Text)[] words)
    {
        var letters = words.SelectMany(w => w.Text.Select((c, i) =>
            new PdfGlyph(c.ToString(), new ScreenRect(w.X + 5 * i, y, 5, 10), i == 0, i == 0))).ToArray();
        var rect = letters.Select(g => g.Bounds).Aggregate((a, b) => a.Union(b));
        return new(rect, letters, column, column);
    }

    [Fact]
    public void OffsetShadowIsOneWordButSeparateLabelsAndStackedSignsAreNotMerged()
    {
        var row = Row(24, 0, (11, "start"), (80, "[CLS]")).Glyphs;
        Assert.True(PdfSelectionLayout.IsOverprint(row, Row(25, 0, (80, "[CLS]")).Glyphs));
        Assert.True(PdfSelectionLayout.IsOverprint(Row(24, 0, (30, "1")).Glyphs, Row(25, 0, (30, "1")).Glyphs));
        Assert.False(PdfSelectionLayout.IsOverprint(row, Row(24, 0, (110, "[CLS]")).Glyphs));
        Assert.False(PdfSelectionLayout.IsOverprint(row, Row(28, 0, (80, "[CLS]")).Glyphs));
        Assert.False(PdfSelectionLayout.IsOverprint(row, Row(24, 0, (80, "[SEP]")).Glyphs));
        Assert.False(PdfSelectionLayout.IsOverprint(row, Row(24, 0, (85, "CLS]")).Glyphs));
        Assert.False(PdfSelectionLayout.IsOverprint(Row(24, 0, (30, ".")).Glyphs, Row(25, 0, (30, ".")).Glyphs));
    }

    [Fact]
    public void ShortFinalCaptionRowJoinsCaptionButNotTheBodyBelow()
    {
        var lines = new List<PdfLine>
        {
            Row(20, -1, (40, "Figure"), (289, "analysis"), (510, "across")),
            Row(34, 0, (40, "subgroups.")),
            Row(48, 0, (40, "body")),
            Row(48, 1, (330, "other"))
        };
        var caption = new ScreenRect(40, 20, 500, 25);
        PdfSelectionLayout.KeepCaptionsTogether(lines, 600, [caption, new(40, 48, 500, 10)]);
        var layer = new PdfTextLayer(lines);
        var selected = layer.ParagraphAt(new(48, 38), caption);
        Assert.Equal("Figure analysis across subgroups.", selected?.Text);
        Assert.Equal(0, lines[2].Column);
        Assert.Equal(1, lines[3].Column);
        Assert.Null(layer.Select(new(1, 0), new(2, 3)));
    }

    [Fact]
    public void TextTableFollowsOneCellIncludingItsShortLastLine()
    {
        var rows = new List<PdfLine>
        {
            Row(40, 0, (40, "Case"), (120, "First"), (150, "observation"), (300, "Other"), (330, "category")),
            Row(54, 0, (120, "second"), (155, "sentence"), (300, "nearby"), (335, "column")),
            Row(68, 0, (120, "end."), (300, "text.")),
            Row(82, 0, (40, "unrelated"), (300, "outside"))
        };
        var letters = rows.Sum(l => l.Glyphs.Length);
        PdfSelectionLayout.SeparateTableCells(rows, [new(40, 40, 410, 38)]);
        var layer = new PdfTextLayer(rows);
        Assert.Equal(8, rows.Count);
        Assert.Equal(letters, rows.Sum(l => l.Glyphs.Length));
        Assert.Equal(0, rows[^1].Column);
        var start = layer.Hit(new(120, 44))!.Value;
        var end = layer.Hit(new(318, 74), start.Row)!.Value;
        Assert.Equal("First observation second sentence end.", layer.Select(start, end)?.Text);
        Assert.Equal("First observation second sentence end.", layer.Select(end, start)?.Text);
        Assert.Equal("Other", layer.WordAt(new(315, 45))?.Text);
    }

    [Fact]
    public void NumericTablesAndOneOffGapsRemainSelectableByRow()
    {
        var rows = Enumerable.Range(0, 4).Select(i => Row(40 + i * 14, 0, (40, "0.555"), (110, "8.50"))).ToList();
        var table = new ScreenRect(40, 40, 480, 60);
        PdfSelectionLayout.SeparateTableCells(rows, [table]);
        Assert.Equal(4, rows.Count);
        rows[0] = Row(40, 0, (40, "first"), (100, "long"), (160, "sentence!"));
        rows[1] = Row(54, 0, (40, "second"), (126, "long"), (230, "sentence!"));
        PdfSelectionLayout.SeparateTableCells(rows, [table]);
        Assert.Equal(4, rows.Count);
        Assert.False(PdfSelectionLayout.SeparatePairedText(rows, 600));
        var metrics = Enumerable.Range(0, 4).Select(i =>
            Row(40 + i * 14, 0, (40, "ClinicalClassifier"), (178, "0.43"), (235, "0.81"))).ToList();
        PdfSelectionLayout.SeparateTableCells(metrics, [table]);
        Assert.Equal(4, metrics.Count);
        var labels = Enumerable.Range(0, 4).Select(i =>
            Row(40 + i * 100, 0, (40, "LongClassifier"), (200, "SecondPlatform"))).ToList();
        PdfSelectionLayout.SeparateTableCells(labels, [new(40, 40, 440, 340)]);
        Assert.Equal(4, labels.Count);
    }

    [Fact]
    public void RepeatedPairedParagraphsUseIndependentColumnsWithoutSplittingAHeading()
    {
        var lines = Enumerable.Range(0, 6).Select(i => Row(40 + 14 * i, 0,
            (50, "Reading"), (95, "the"), (120, "same"), (160, "case"),
            (332, "Another"), (378, "side"), (413, "of"), (430, "example"))).ToList();
        lines.Add(Row(134, 0, (332, "short")));
        lines.Insert(0, Row(26, 0, (220, "A"), (237, "heading"), (275, "across"), (313, "columns")));
        Assert.True(PdfSelectionLayout.SeparatePairedText(lines, 600));
        Assert.Equal(-1, lines[0].Column);
        var layer = new PdfTextLayer(lines);
        var start = layer.Hit(new(50, 46))!.Value;
        var end = layer.Hit(new(345, 117), start.Row)!.Value;
        var selected = layer.Select(start, end)!;
        Assert.Equal(6, selected.Lines.Length);
        Assert.DoesNotContain("Another", selected.Text);
        Assert.Equal(1, lines[^1].Column);
        Assert.Equal(selected.Text, layer.ParagraphAt(new(52, 74), new ScreenRect(40, 38, 485, 90))?.Text);
    }
}
