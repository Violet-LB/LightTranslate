using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

public static partial class DocumentColumnPolicy
{
    // 只用重复出现的左右边缘，不以某一个词间空格作为分栏依据。
    private static DocumentColumnLayout? AlignedColumns(ScreenRect page, IReadOnlyList<DocumentWord> words)
    {
        if (page.Width < 240 || words.Count < MinWords) return null;
        var flow = words.Where(w => w.Rect.Width > 0 && !DocumentTextBlockBuilder.IsVerticallyRotated(w)).ToArray();
        var center = page.CenterX;
        var range = page.Width * .155;
        var minGap = Math.Max(9.5, Math.Min(11, page.Width * .017));
        var maxGap = page.Width * .105;
        double[] CommonEdges(IEnumerable<double> points) => points.Where(x => Math.Abs(x - center) < range)
            .GroupBy(x => Math.Round(x)).Where(g => g.Count() >= 5)
            .OrderByDescending(g => g.Count()).Take(14).Select(g => g.Average()).ToArray();
        var left = CommonEdges(flow.Select(w=>w.Rect.Right));
        var right = CommonEdges(flow.Select(w=>w.Rect.Left));
        if (left.Length == 0 || right.Length == 0) return null;
        var rows = Baselines(flow);
        var bestScore = 0d;
        ScreenRect? best = null;
        foreach (var end in left)
        foreach (var start in right)
        {
            var gap = start-end;
            if (gap < minGap || gap > maxGap) continue;
            var middle = (start+end)/2;
            var ends = 0;
            var starts = 0;
            var both = 0;
            var crossings = 0;
            var first = double.PositiveInfinity;
            var last = double.NegativeInfinity;
            foreach (var (y,line) in rows)
            {
                if (line.Count < 3) continue;
                if (line.Any(w => w.Rect.Right > end + 1.35 && w.Rect.Left < start - 1.35))
                {
                    crossings++;
                    continue;
                }
                var l = line.Where(w => w.Rect.CenterX < middle).ToArray();
                var r = line.Where(w => w.Rect.CenterX > middle).ToArray();
                bool IsText(DocumentWord[] side) => side.Length >= 3 &&
                    side.Max(w => w.Rect.Right)-side.Min(w => w.Rect.Left) >= page.Width * .22 &&
                    side.Sum(w => w.Rect.Width) >= page.Width * .13;
                var alignedLeft = IsText(l) && Math.Abs(l.Max(w=>w.Rect.Right)-end) < 1.6;
                var alignedRight = IsText(r) && Math.Abs(r.Min(w=>w.Rect.Left)-start) < 1.6;
                if (alignedLeft) ends++;
                if (alignedRight) starts++;
                if (alignedLeft && alignedRight) both++;
                if (alignedLeft || alignedRight) { first = Math.Min(y,first); last = Math.Max(y,last); }
            }
            if (Math.Min(ends, starts) < 5 || ends + starts < 14 || last-first < page.Height*.075) continue;
            if (both < 3 && (Math.Min(ends,starts) < 7 || crossings > ends+starts)) continue;
            var score = Math.Min(ends,starts)*3 + ends + starts + both - Math.Abs(middle-center)/page.Width*15;
            if (score <= bestScore) continue;
            bestScore = score;
            best = ScreenRect.FromBounds(end,page.Top,start,page.Bottom);
        }
        return best is { } gutter ? new DocumentColumnLayout(BuildColumns(page,[gutter]),[gutter],
            $"行边界检出 2 栏（{gutter.Left:F1}–{gutter.Right:F1}）") : null;
    }

    /// <summary>参考相同纸宽的前页。仅在本页仍有两侧对齐证据时沿用，避免参考文献的悬挂缩进改变栏缝。</summary>
    public static DocumentColumnLayout ForPage(ScreenRect page, IReadOnlyList<DocumentWord> words,
        IReadOnlyList<ScreenRect> prior)
    {
        var detected = Detect(page,words);
        if (prior.Count == 0 || words.Count < MinWords) return detected;
        var cluster = prior.GroupBy(g=>Math.Round(g.CenterX / 4)).OrderByDescending(g=>g.Count()).First();
        var samples = cluster.OrderBy(g=>g.Width).ToArray();
        var candidate = samples[samples.Length/2];
        if (detected.Gutters.Count == 1 && Math.Abs(detected.Gutters[0].Left-candidate.Left) <= 1 &&
            Math.Abs(detected.Gutters[0].Right-candidate.Right) <= 1) return detected;
        var l = words.Where(w => Math.Abs(w.Rect.Right-candidate.Left)<2).Select(w=>Math.Round(w.Rect.CenterY/4)).Distinct().Count();
        var r = words.Where(w => Math.Abs(w.Rect.Left-candidate.Right)<2).Select(w=>Math.Round(w.Rect.CenterY/4)).Distinct().Count();
        if (samples.Length < 2 || l < 5 || r < 5 || l + r < 14)
        {
            if (detected.IsMultiColumn || !HasShortContinuation(page, words, candidate)) return detected;
        }
        var gap = ScreenRect.FromBounds(candidate.Left,page.Top,candidate.Right,page.Bottom);
        return new(BuildColumns(page,[gap]), [gap],"同版心的相邻页与本页边界吻合");
    }

    // 一栏末尾只剩两三行，下方又有通栏图表。仅当本页存在连续对齐的字行，
    // 且一侧有足够长的正文时，才沿用同纸宽前页的栏缝。通栏内容仍由 AssignBands 单独排。
    private static bool HasShortContinuation(ScreenRect page, IReadOnlyList<DocumentWord> words, ScreenRect gap)
    {
        if (gap.Width < 10 || gap.Width > page.Width * .1 ||
            Math.Abs(gap.CenterX - page.CenterX) > page.Width * .12) return false;
        const double tolerance = 2.75;
        var left = words.Count(w => Math.Abs(w.Rect.Right - gap.Left) <= tolerance);
        var right = words.Count(w => Math.Abs(w.Rect.Left - gap.Right) <= tolerance);
        if (Math.Min(left, right) < 3 || Math.Max(left, right) < 7) return false;

        var pairs = 0;
        var parallel = 0;
        var fullRows = 0;
        var previousY = double.NegativeInfinity;
        foreach (var (y, row) in Baselines(words))
        {
            if (row.Count < 4) continue;
            if (row.Any(w => w.Rect.Left < gap.Right - tolerance && w.Rect.Right > gap.Left + tolerance))
            {
                pairs = parallel = fullRows = 0;
                continue;
            }
            var a = row.Where(w => w.Rect.CenterX < gap.CenterX).ToArray();
            var b = row.Where(w => w.Rect.CenterX > gap.CenterX).ToArray();
            if (a.Length == 0 || b.Length == 0) continue;
            var atLeft = Math.Abs(a.Max(w => w.Rect.Right) - gap.Left) <= tolerance;
            var atRight = Math.Abs(b.Min(w => w.Rect.Left) - gap.Right) <= tolerance;
            if (!atLeft && !atRight) continue;
            if (y - previousY > Math.Clamp(row.Max(w => w.Style.FontSize) * 3, 20, 40))
                pairs = fullRows = 0;
            previousY = y;
            bool Full(DocumentWord[] side) => side.Length >= 3 &&
                side.Max(w => w.Rect.Right) - side.Min(w => w.Rect.Left) >= page.Width * .21 &&
                side.Sum(w => w.Rect.Width) >= page.Width * .13;
            var fullLeft = Full(a);
            var fullRight = Full(b);
            if (fullLeft || fullRight) parallel++;
            if (!atLeft || !atRight) continue;
            if (fullLeft || fullRight) pairs++;
            if (fullLeft && fullRight) fullRows++;
            // 另一侧若夹有居中的公式，也要有多行在相同的空白带两侧。
            if (fullRows >= 2 && (pairs >= 3 || parallel >= 7)) return true;
        }
        return false;
    }

    // 首栏的摘要常缩进两侧，使统计得到的空白带宽于正文栏缝。用多行真正成对的
    // 左行末、右行首收窄空白带。已保存的旧页和新解析的页面都经过这里。
    private static ScreenRect BodyGutter(ScreenRect gap, List<(double CenterY,List<DocumentWord> Words)> rows)
    {
        if (gap.Width < 17) return gap;
        var pairs = new List<(double End,double Start)>();
        foreach (var (_, row) in rows)
        {
            if (row.Count < 4) continue;
            var sorted = row.OrderBy(w=>w.Rect.Left).ToArray();
            for (var i=2; i<=sorted.Length-2; i++)
            {
                var end = sorted[i-1].Rect.Right;
                var start = sorted[i].Rect.Left;
                if (start-end < MinGapPoints || end > gap.Right-MinGapPoints || start < gap.Left+MinGapPoints)
                    continue;
                if (Math.Abs(end-gap.Left)>2 && Math.Abs(start-gap.Right)>2) continue;
                pairs.Add((end,start));
                break;
            }
        }
        if (pairs.Count<4) return gap;
        var support = Math.Max(3, pairs.Count/8);
        var left = Math.Max(gap.Left,pairs.Select(p=>p.End).OrderDescending().ElementAt(support-1));
        var right = Math.Min(gap.Right,pairs.Select(p=>p.Start).Order().ElementAt(support-1));
        return right-left >= MinGapPoints ? ScreenRect.FromBounds(left,gap.Top,right,gap.Bottom) : gap;
    }

    internal static IReadOnlyList<DocumentBandLayout> AssignBands(ScreenRect page, IReadOnlyList<DocumentWord> words,
        DocumentColumnLayout layout)
    {
        var rows = Baselines(words);
        var gap = BodyGutter(layout.Gutters[0], rows);
        var result = new List<DocumentBandLayout>();
        var wide = new List<DocumentWord>();
        var left = new List<DocumentWord>();
        var right = new List<DocumentWord>();
        void Flush(List<DocumentWord> group, int column)
        {
            if (group.Count == 0) return;
            var rect = ScreenRect.FromBounds(page.Left,group.Min(w=>w.Rect.Top),page.Right,group.Max(w=>w.Rect.Bottom));
            result.Add(new DocumentBandLayout(rect,layout,column) { Assigned = group.ToArray() });
            group.Clear();
        }
        // 只检查实际栏缝的中心。标点、斜体和行末连字符允许略微伸出栏边。
        var radius = Math.Min(4, gap.Width * .34);
        foreach (var (_, row) in rows)
        {
            var spans = row.Any(w => w.Rect.Left < gap.CenterX + radius && w.Rect.Right > gap.CenterX - radius)
                && row.Min(w=>w.Rect.Left) < gap.Left && row.Max(w=>w.Rect.Right) > gap.Right;
            if (spans)
            {
                Flush(left,0);
                Flush(right,1);
                wide.AddRange(row);
            }
            else
            {
                Flush(wide,-1);
                foreach (var word in row)
                    (word.Rect.CenterX <= gap.CenterX ? left : right).Add(word);
            }
        }
        Flush(wide,-1);
        Flush(left,0);
        Flush(right,1);
        return result;
    }
}
