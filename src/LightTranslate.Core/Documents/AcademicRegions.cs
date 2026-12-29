using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>用明确的图注、表头和印刷边界恢复整幅图表，防止图中小字和表格内部分组成为正文。</summary>
public static class AcademicRegions
{
    public static double OverlapX(ScreenRect left, ScreenRect right) =>
        Math.Max(0,Math.Min(left.Right,right.Right)-Math.Max(left.Left,right.Left)) /
        Math.Max(1,Math.Min(left.Width,right.Width));

    public static bool HasCenter(ScreenRect region, ScreenRect content) =>
        content.CenterX >= region.Left && content.CenterX <= region.Right &&
        content.CenterY >= region.Top && content.CenterY <= region.Bottom;

    public static (List<ScreenRect> Figures,List<ScreenRect> Tables) Detect(
        ScreenRect page, IReadOnlyList<DocumentTextLine> lines, IReadOnlyList<DocumentWord> words, IReadOnlyList<ScreenRect> graphics)
    {
        var frames = graphics.Where(g=>g.Width >= page.Width * .17 && g.Height>=23 &&
            g.Height <= page.Height*.63 && g.Width<=page.Width*.985).ToArray();
        var rules = graphics.Where(g=>g.Width >= page.Width*.20 && g.Height<2.2 && g.Width < page.Width*.98)
            .OrderBy(g=>g.Top).ToArray();
        var figures = new List<ScreenRect>();
        var tables = new List<ScreenRect>();
        foreach (var line in lines.Where(l=>AcademicParagraphs.CaptionLine(l.Text)).Take(42))
        {
            var label = line.Rect;
            if (DocumentCaptionPolicy.HasFigurePrefix(line.Text))
            {
                var frame = frames.Where(g=>label.Top-g.Bottom is >= -1 and <= 31 &&
                    g.Width >= .53*label.Width && OverlapX(g,label)>.72)
                    .OrderByDescending(g=>g.Area).FirstOrDefault();
                if (frame.IsEmpty || figures.Any(g=>g.OverlapRatio(frame)>.86)) continue;
                var ordinaryText = lines.Count(l=>HasCenter(frame,l.Rect) && l.Rect.Width>frame.Width*.6 &&
                    l.Style.FontSize >= Math.Max(8.5,line.Style.FontSize*1.12) && l.Text.Length > 40);
                if (ordinaryText < 4) figures.Add(frame);
            }
            else if (DocumentCaptionPolicy.HasTablePrefix(line.Text))
            {
                foreach (var start in rules.Where(r=>r.Top-label.Bottom is >= 0 and <= 83 && OverlapX(r,label)>.68))
                {
                    var ends = rules.Where(r=>r.Top-start.Top>4 && r.Top-start.Top < page.Height*.72 &&
                            Math.Abs(start.Left-r.Left)<3.5 && Math.Abs(start.Right-r.Right)<3.5)
                        .Take(42).ToArray();
                    if (ends.Length < 2) continue;
                    var found = false;
                    foreach (var end in ends.Skip(1).Reverse())
                    {
                        var rect = ScreenRect.FromBounds(start.Left-1,start.Top-1,start.Right+1,end.Bottom+1);
                        if (rect.Height < 18 || lines.Any(l=>HasCenter(rect,l.Rect) &&
                            (AcademicParagraphs.CaptionLine(l.Text) || AcademicParagraphs.IsHeading(l.Text,l.Style)))) continue;
                        var numbers = words.Where(w=>HasCenter(rect,w.Rect) && w.Text.Length < 14 &&
                            w.Text.Any(char.IsDigit)).ToArray();
                        if (numbers.Length < 6 || numbers.Select(w=>Math.Round(w.Rect.CenterY/4)).Distinct().Count()<2) continue;
                        if (!tables.Any(other=>other.OverlapRatio(rect)>.80)) tables.Add(rect);
                        found = true;
                        break;
                    }
                    if (found) break;
                }
            }
        }
        return (figures,tables);
    }
}
