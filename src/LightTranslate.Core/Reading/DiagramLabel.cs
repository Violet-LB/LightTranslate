using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

/// <summary>只接受能在实际图像上定位的文字。Box 是原图中的归一化坐标，原点在左上角。</summary>
public sealed record DiagramLabel(int Id, string Text, ScreenRect Box, bool FromOcr = false)
{
    public static DiagramLabel[] FromPage(PdfTextLayer layer, ScreenRect region)
    {
        if (region.IsEmpty) return [];
        var labels = new List<DiagramLabel>();
        foreach (var row in layer.Rows.Where(l => region.IntersectsWith(l.Bounds)))
        {
            var name = new StringBuilder();
            ScreenRect box = default;
            void Flush()
            {
                var text = name.ToString().Trim();
                if (!box.IsEmpty && text.Length is >= 2 and <= 88 && text.Any(char.IsLetter))
                {
                    var area = ScreenRect.FromBounds(
                        Math.Clamp((box.Left - region.Left) / region.Width, 0, 1),
                        Math.Clamp((box.Top - region.Top) / region.Height, 0, 1),
                        Math.Clamp((box.Right - region.Left) / region.Width, 0, 1),
                        Math.Clamp((box.Bottom - region.Top) / region.Height, 0, 1));
                    if (!area.IsEmpty && !labels.Any(l => l.Text == text && l.Box.OverlapRatio(area) > .75))
                        labels.Add(new(0, text, area));
                }
                box = default;
                name.Clear();
            }

            foreach (var glyph in row.Glyphs)
            {
                var g = glyph.Bounds;
                if (g.CenterX < region.Left || g.CenterX > region.Right ||
                    g.CenterY < region.Top || g.CenterY > region.Bottom) continue;
                var gap = g.Left - box.Right;
                // 同一条基线上的相邻节点不能拼成一句。叠印的旧图层也单独处理。
                if (!box.IsEmpty && (gap > Math.Max(2.5, Math.Max(g.Height, box.Height) * .87) ||
                    glyph.WordStart && gap < -Math.Max(1.5, g.Height * .45))) Flush();
                if (!box.IsEmpty && (glyph.SpaceBefore || gap > Math.Max(.9, g.Height * .25))) name.Append(' ');
                name.Append(glyph.Text);
                box = box.IsEmpty ? g : box.Union(g);
            }
            Flush();
            if (labels.Count >= 180) break;
        }
        return Renumber(labels);
    }

    public static DiagramLabel[] Renumber(IEnumerable<DiagramLabel> labels) => labels
        .Where(l => l.Text.Length is > 0 and <= 88 && !l.Box.IsEmpty && new ScreenRect(0, 0, 1, 1).Contains(l.Box, 0))
        .OrderBy(l => Math.Round(l.Box.CenterY * 100)).ThenBy(l => l.Box.Left)
        .Take(160).Select((label, i) => label with { Id = i + 1 }).ToArray();

    private static readonly Regex Words = new(@"[a-zA-Z][a-zA-Z0-9]*|[\u4e00-\u9fff]{2,}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HashSet<string> Common = new(
        "the and for with was were from their this that here into than has have are should can must its our them data using new you what how which such also model models step first second then".Split(' '),
        StringComparer.OrdinalIgnoreCase);

    internal static string[] Terms(string text) => Words.Matches(text)
        .Select(m => m.Value).Where(t => t.Length > 1 && !Common.Contains(t) &&
            (t.Length >= 4 || t.All(char.IsUpper) || t[0] >= '\u4e00')).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();

    internal static int Score(string text, string[] keys)
    {
        var hits = 0;
        foreach (var key in keys)
        {
            var index = 0;
            while ((index = text.IndexOf(key, index, StringComparison.OrdinalIgnoreCase)) >= 0)
            {
                var end = index + key.Length;
                if (key[0] >= '\u4e00' || (index == 0 || !char.IsAsciiLetterOrDigit(text[index - 1])) &&
                    (end == text.Length || !char.IsAsciiLetterOrDigit(text[end])))
                {
                    hits++;
                    break;
                }
                index = end;
            }
        }
        return hits;
    }
}
