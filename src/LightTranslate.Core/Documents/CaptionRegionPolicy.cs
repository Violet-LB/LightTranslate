using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>在图表标题附近验证三线表和分散绘制的柱状图。标题、矢量线及单元格必须相互印证。</summary>
public static class CaptionRegionPolicy
{
    private static readonly Regex Caption = new(
        @"^(?:tab(?:le)?\.?|fig(?:ure)?\.?|[图表])\s*(?:[A-Z]?\d+|[IVX]+)\s*[.:：．]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static (List<ScreenRect> Tables, List<ScreenRect> Plots) Find(
        ScreenRect page, IReadOnlyList<DocumentSegment> segments,
        IReadOnlyList<DocumentTextLine> lines, IReadOnlyList<DocumentWord> words)
    {
        var tables = new List<ScreenRect>();
        var plots = new List<ScreenRect>();
        var rules = segments.Where(s => s.IsHorizontal && s.Length >= Math.Max(44, page.Width * 0.11))
            .Select(s => s.ToRect()).OrderBy(r => r.Top).ToArray();
        if (rules.Length is < 2 or > 900) return (tables, plots);
        foreach (var caption in lines.Where(l => Caption.IsMatch(l.Text.Trim())).Take(48))
        {
            if (DocumentCaptionPolicy.HasTablePrefix(caption.Text))
            {
                foreach (var start in rules.Where(r => r.Top >= caption.Rect.Bottom - 1 &&
                    r.Top - caption.Rect.Bottom < 40 && HorizontalOverlap(r, caption.Rect) > 0.55))
                {
                    var edges = rules.Where(r => r.Top > start.Top + 4 &&
                        r.Top - start.Top < page.Height * 0.50 &&
                        Math.Abs(r.Left - start.Left) < 5 && Math.Abs(r.Right - start.Right) < 5)
                        .Take(36).ToArray();
                    if (edges.Length < 2) continue;
                    foreach (var end in edges.Skip(1).Reverse())
                    {
                        var area = start.Union(end).Inflate(1);
                        if (lines.Any(l => area.Contains(l.Rect) && Caption.IsMatch(l.Text.Trim()))) continue;
                        if (!HasAlignedCells(words, area)) continue;
                        if (!tables.Any(r => r.OverlapRatio(area) > 0.85)) tables.Add(area);
                        break;
                    }
                    if (tables.Any(r => r.Contains(start))) break;
                }
                continue;
            }

            // 柱状图通常将左标签、长条与右数值分别绘制，单根线的包围盒没有可用面积。
            var above = rules.Where(r => r.Bottom < caption.Rect.Top &&
                caption.Rect.Top - r.Top < page.Height * 0.30 &&
                HorizontalOverlap(r, caption.Rect) > 0.35).OrderByDescending(r => r.Top).Take(70).ToArray();
            foreach (var end in above.Where(r => caption.Rect.Top - r.Bottom <= 48))
            {
                var bars = above.Where(r => r.Top <= end.Top && Math.Abs(r.Left - end.Left) < 2.5 &&
                    r.Top > end.Top - page.Height * 0.22).ToArray();
                if (bars.Length < 3 || bars.Max(b => b.Width) - bars.Min(b => b.Width) < 5) continue;
                var region = bars.Aggregate((a, b) => a.Union(b));
                if (region.Height < 24 || region.Width > page.Width * 0.8) continue;
                var labels = words.Where(w => w.Rect.CenterY >= region.Top - 12 &&
                    w.Rect.CenterY <= region.Bottom + 12 && w.Rect.CenterX >= Math.Min(caption.Rect.Left, region.Left) - 8 &&
                    w.Rect.CenterX <= region.Right + 70).ToArray();
                if (labels.Length is < 3 or > 56 || labels.Count(w => w.Text.Any(char.IsDigit)) < 2 ||
                    labels.Any(w => w.Text.Length > 24)) continue;
                var figure = labels.Aggregate(region, (a, b) => a.Union(b.Rect)).Inflate(4);
                if (figure.Bottom >= caption.Rect.Top || figure.Area > page.Area * 0.24 ||
                    plots.Any(p => p.OverlapRatio(figure) > 0.5)) continue;
                plots.Add(figure);
                break;
            }
        }
        return (tables, plots);
    }

    private static double HorizontalOverlap(ScreenRect a, ScreenRect b) =>
        Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) / Math.Max(1, Math.Min(a.Width, b.Width));

    private static bool HasAlignedCells(IReadOnlyList<DocumentWord> words, ScreenRect area)
    {
        var rows = new List<List<DocumentWord>>();
        foreach (var word in words.Where(w => area.Contains(w.Rect, 2)).OrderBy(w => w.Rect.CenterY))
        {
            if (rows.Count == 0 || word.Rect.CenterY - rows[^1][0].Rect.CenterY > 3)
                rows.Add([]);
            rows[^1].Add(word);
        }
        if (rows.Count < 3) return false;
        var numeric = 0;
        var columnar = 0;
        foreach (var row in rows)
        {
            row.Sort((a, b) => a.Rect.Left.CompareTo(b.Rect.Left));
            var gaps = row.Skip(1).Where((w, i) => w.Rect.Left - row[i].Rect.Right > 9).Count();
            if (gaps >= 2 && row.Count(w => w.Text.Any(char.IsDigit)) >= 2) numeric++;
            if (gaps >= 2) columnar++;
            if (gaps == 0 && row.Count >= 12) return false;
        }
        return numeric >= 2 && columnar >= 3;
    }
}
