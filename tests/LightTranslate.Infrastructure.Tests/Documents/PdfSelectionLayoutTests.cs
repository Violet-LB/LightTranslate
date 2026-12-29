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
}
