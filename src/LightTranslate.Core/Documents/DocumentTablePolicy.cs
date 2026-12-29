using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>输入线段：PDF 的绘制操作，用于表格框线检测。</summary>
public readonly record struct DocumentSegment(
    double X1,
    double Y1,
    double X2,
    double Y2)
{
    public bool IsHorizontal => Math.Abs(Y1 - Y2) <= 0.6;

    public bool IsVertical => Math.Abs(X1 - X2) <= 0.6;

    public double Length => Math.Sqrt(
        ((X2 - X1) * (X2 - X1)) + ((Y2 - Y1) * (Y2 - Y1)));

    public ScreenRect ToRect(double thickness = 0.6) =>
        ScreenRect.FromBounds(
            Math.Min(X1, X2),
            Math.Min(Y1, Y2) - thickness / 2,
            Math.Max(X1, X2),
            Math.Max(Y1, Y2) + thickness / 2);
}

/// <summary>判定出的表格区域。区域内的一切文字都不翻译，像素原样保留。</summary>
public sealed record DocumentTableRegion(
    ScreenRect Rect,
    string Reason,
    int PageNumber);

/// <summary>
/// 表格区域判定。两条互补的规则：
/// ① 框线（booktabs 三线表与全网格表都能命中）；
/// ② 列对齐（无框线表：同一页内存在 ≥3 行、每行 ≥2 个纵向对齐的"单元"）。
/// </summary>
public static class DocumentTablePolicy
{
    /// <summary>水平线至少要有正文栏宽的这个比例，才可能是一条表格横线。</summary>
    public const double MinRuleWidthRatio = 0.14;

    /// <summary>
    /// 同一张表里相邻两条横线的最大纵向间距（点）。表格可以很高（横线之间隔着一整块
    /// 表体），但页面级的装饰线之间不会有这个量级的关系，所以它同时是"合并候选"的容差。
    /// </summary>
    public const double MaxRuleGapPoints = 160;

    /// <summary>
    /// 无框线表至少要有的行数。3 行本身太容易被正文凑出来，因此真正的护栏是
    /// <see cref="MaxTableCellWords"/> 与 <see cref="MaxTableCellWidthRatio"/>
    /// （"每个单元都短且窄"），而不是行数。
    /// </summary>
    public const int MinColumnarRows = 3;

    /// <summary>无框线表每行至少要有的单元数。</summary>
    public const int MinColumnarCells = 2;

    /// <summary>单个表格单元最多允许的词数（正文"单元"必然远超这个数）。</summary>
    public const int MaxTableCellWords = 8;

    /// <summary>单个表格单元最宽只能占该行宽度的这个比例。</summary>
    public const double MaxTableCellWidthRatio = 0.3;

    /// <summary>切分单元的最小空隙（点）；与行高比例取较大者。</summary>
    public const double MaxTableCellGapPoints = 12;

    public static IReadOnlyList<DocumentTableRegion> Detect(
        int pageNumber,
        ScreenRect pageBox,
        IReadOnlyList<DocumentSegment> segments,
        IReadOnlyList<DocumentTextLine> lines) =>
        DetectFromSegments(pageNumber, pageBox, segments, lines)
            .Concat(DetectColumnar(pageNumber, lines))
            .ToArray();

    /// <summary>
    /// 规则 ① 的简化入口（没有文本行可参考时）。保留这个重载是为了不破坏既有调用方与
    /// 单元测试——只给框线时无法证明"区域里有表格内容"，因此不做内容收紧。
    /// </summary>
    public static IReadOnlyList<DocumentTableRegion> DetectFromSegments(
        int pageNumber,
        ScreenRect pageBox,
        IReadOnlyList<DocumentSegment> segments) =>
        DetectFromSegments(pageNumber, pageBox, segments, []);

    /// <summary>
    /// 规则 ①：框线。分组合并成"表格候选"，再要求候选里**真的有表格内容**。
    ///
    /// 只数横线是不够的：论文标题上下各有一条装饰性长横线（设计上就是两条平行线），
    /// 两条线的间距一旦落进 <see cref="MaxRuleGapPoints"/>，就会被合并成一个"三线表"，
    /// 把整个标题连同作者块一起判成表格、整块不翻译。实测就是这样丢掉了标题。
    /// 因此这里改为要求候选区域内满足其一：
    /// ① 有 ≥2 条几乎贯穿区域的竖线（真网格表）；
    /// ② 区域内有 ≥<see cref="MinColumnarRows"/> 个文本行**能各切成 ≥2 个单元**
    ///    （真三线表：表头行 + 数据行）。
    /// </summary>
    public static IReadOnlyList<DocumentTableRegion> DetectFromSegments(
        int pageNumber,
        ScreenRect pageBox,
        IReadOnlyList<DocumentSegment> segments,
        IReadOnlyList<DocumentTextLine> lines)
    {
        if (segments.Count == 0 || pageBox.Width <= 0)
        {
            return [];
        }

        var minWidth = pageBox.Width * MinRuleWidthRatio;
        var horizontals = segments
            .Where(segment => segment.IsHorizontal && segment.Length >= minWidth)
            .Select(segment => segment.ToRect())
            .ToArray();
        var verticals = segments
            .Where(segment => segment.IsVertical &&
                segment.Length >= pageBox.Height * 0.02)
            .Select(segment => segment.ToRect())
            .ToArray();

        if (horizontals.Length < 2 && verticals.Length < 2)
        {
            return [];
        }

        // 把互相在纵向/横向上靠得很近的线合并成候选区域。
        var candidates = new List<ScreenRect>();
        foreach (var rule in horizontals)
        {
            candidates.Add(rule);
        }

        foreach (var rule in verticals)
        {
            candidates.Add(rule);
        }

        var merged = Merge(candidates, MaxRuleGapPoints);
        var regions = new List<DocumentTableRegion>();
        foreach (var region in merged)
        {
            var horizontalsInRegion = horizontals
                .Where(rule => IsInside(rule, region))
                .ToArray();
            var verticalsInRegion = verticals
                .Where(rule => IsInside(rule, region))
                .ToArray();
            var horizontalCount = horizontalsInRegion.Length;
            var verticalCount = verticalsInRegion.Length;

            if (region.Width < pageBox.Width * 0.1 ||
                region.Height < 4)
            {
                continue;
            }

            // 三线表：≥2 条横线即可；全网格表：再加 ≥2 条竖线。两种形状都要求
            // 至少两条长横线，否则"一条横线 + 两条竖线"（页面分隔线）会被当成表格。
            if (horizontalCount < 2)
            {
                continue;
            }

            // 合并是"传递"的：横线之间连续间隔都不大，整体跨度仍可能很大。
            // 真正的表格里这些线必须真的分布在这个区域里。
            if (!LinesSupportRegion(region, horizontalsInRegion, verticalsInRegion))
            {
                continue;
            }

            // 关键收紧：区域里必须有"表格内容"，否则装饰性横线会被当成表格，
            // 连带把区域内的标题一起判成"表格数据不翻译"。
            if (!HasTabularContent(region, horizontalsInRegion, verticalsInRegion, lines))
            {
                continue;
            }

            regions.Add(new DocumentTableRegion(
                region,
                $"框线规则：{horizontalCount} 条横线 / {verticalCount} 条竖线",
                pageNumber));
        }

        return regions;
    }

    private static bool IsInside(ScreenRect rule, ScreenRect region) =>
        rule.CenterY >= region.Top - 2 &&
        rule.CenterY <= region.Bottom + 2 &&
        rule.CenterX >= region.Left - 2 &&
        rule.CenterX <= region.Right + 2;

    /// <summary>
    /// 候选区域里是否有"表格内容"：真网格表看竖线，真三线表看能不能切出多行多列。
    /// 两条装饰性横线 + 一段居中文字会因为切不出多列而被否掉。
    /// </summary>
    private static bool HasTabularContent(
        ScreenRect region,
        IReadOnlyList<ScreenRect> horizontals,
        IReadOnlyList<ScreenRect> verticals,
        IReadOnlyList<DocumentTextLine> lines)
    {
        var spanning = verticals.Count(rule => rule.Height >= region.Height * 0.8);
        if (spanning >= 2)
        {
            return true;
        }

        if (lines.Count == 0)
        {
            // 拿不到文本行时不能证明"没有内容"，维持原判（宁可漏翻也不能把真表格翻坏）。
            return horizontals.Count >= 2;
        }

        var inside = lines
            .Where(line =>
                line.Rect.CenterY >= region.Top &&
                line.Rect.CenterY <= region.Bottom)
            .ToArray();
        var columnar = inside.Count(line =>
            SplitIntoCells(line).Count >= MinColumnarCells);
        return columnar >= MinColumnarRows;
    }

    /// <summary>
    /// 区域里的线要真的连成一张表。
    ///
    /// 网格表：只要有两根几乎贯穿整个区域的竖线，横线就被它们连起来了，
    /// 横线间距可以很大（一张网格表的两条横线本来就可能隔着一整块表体）。
    /// 只有横线时（三线表）：相邻横线的间距不能超过 <see cref="MaxRuleGapPoints"/>。
    /// </summary>
    private static bool LinesSupportRegion(
        ScreenRect region,
        IReadOnlyList<ScreenRect> horizontals,
        IReadOnlyList<ScreenRect> verticals)
    {
        var spanning = verticals.Count(rule =>
            rule.Height >= region.Height * 0.8);
        if (spanning >= 2)
        {
            return true;
        }

        var rows = horizontals
            .Select(rule => rule.CenterY)
            .OrderBy(value => value)
            .ToArray();
        for (var i = 1; i < rows.Length; i++)
        {
            if (rows[i] - rows[i - 1] > MaxRuleGapPoints)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 规则 ②：列对齐。把行按"每行有 ≥2 个显著水平间隔的单元"聚合，
    /// 连续 ≥3 行且单元的 X 边界互相对齐即判为表格。
    /// </summary>
    public static IReadOnlyList<DocumentTableRegion> DetectColumnar(
        int pageNumber,
        IReadOnlyList<DocumentTextLine> lines)
    {
        if (lines.Count < MinColumnarRows)
        {
            return [];
        }

        // 页宽用于"单元宽度"的判定参照；调用方没给时退回本页最长行的宽度。
        var pageWidth = lines.FirstOrDefault(line => line.PageWidth > 0)?.PageWidth ?? 0;
        var ordered = lines
            .OrderBy(line => line.Rect.Top)
            .ThenBy(line => line.Rect.Left)
            .ToArray();
        var referenceWidth = pageWidth > 0
            ? pageWidth
            : ordered.Max(line => line.Rect.Width);

        // 每一行都必须是"像表格的一行"：单元短（≤8 个词）且窄（≤ 页宽的 30%）。
        // 两端对齐的正文即使被词间距切出多个"单元"，也总有一个又长又宽的单元。
        var candidates = ordered
            .Where(line => LooksLikeTableRow(line, referenceWidth))
            .ToArray();
        if (candidates.Length < MinColumnarRows)
        {
            return [];
        }

        var current = new List<DocumentTextLine>();
        var regions = new List<DocumentTableRegion>();
        foreach (var line in candidates)
        {
            if (current.Count > 0)
            {
                var previous = current[^1];
                var gap = line.Rect.Top - previous.Rect.Bottom;
                var lineHeight = Math.Max(1, previous.Rect.Height);
                if (gap > lineHeight * 1.5)
                {
                    Flush(current, regions, pageNumber);
                    current.Clear();
                }
            }

            current.Add(line);
        }

        Flush(current, regions, pageNumber);
        return regions;
    }

    private static void Flush(
        List<DocumentTextLine> rows,
        List<DocumentTableRegion> regions,
        int pageNumber)
    {
        if (rows.Count < MinColumnarRows)
        {
            return;
        }

        // 要求这些行的列边界真的对齐：用第一行切出的列，检查其它行的单元是否落在同一批列里。
        var columns = InferColumns(rows[0]);
        if (columns.Count < MinColumnarCells)
        {
            return;
        }

        var bounds = InferColumnBounds(rows[0], columns);
        var aligned = rows.Count(row => CountColumnsHit(row, bounds) >=
            Math.Min(MinColumnarCells, columns.Count));
        if (aligned < MinColumnarRows)
        {
            return;
        }

        var left = rows.Min(row => row.Rect.Left);
        var right = rows.Max(row => row.Rect.Right);
        var top = rows.Min(row => row.Rect.Top);
        var bottom = rows.Max(row => row.Rect.Bottom);
        var region = ScreenRect.FromBounds(left, top, right, bottom);
        if (regions.Any(existing => existing.Rect.IntersectsWith(region)))
        {
            return;
        }

        regions.Add(new DocumentTableRegion(
            region,
            $"列对齐规则：{rows.Count} 行 × {columns.Count} 列",
            pageNumber));
    }

    /// <summary>
    /// 一行是否像表格的一行：能切出 ≥2 个单元，且每个单元都短（≤ 8 个词）且窄
    /// （≤ 页宽的 30%）。正文行即使被词间距切出多个"单元"，也总有一个又长又宽。
    /// </summary>
    private static bool LooksLikeTableRow(
        DocumentTextLine line,
        double referenceWidth)
    {
        var cells = SplitIntoCells(line);
        if (cells.Count < MinColumnarCells)
        {
            return false;
        }

        var width = referenceWidth > 0 ? referenceWidth : line.Rect.Width;
        return cells.All(cell =>
            cell.Words <= MaxTableCellWords &&
            cell.Width <= width * MaxTableCellWidthRatio);
    }

    /// <summary>按"行内显著空隙"把一行切成单元（词数与宽度都返回）。</summary>
    private static IReadOnlyList<(int Words, double Width)> SplitIntoCells(
        DocumentTextLine line)
    {
        if (line.WordRects.Count < MinColumnarCells)
        {
            return [];
        }

        var ordered = line.WordRects
            .OrderBy(rect => rect.Left)
            .ToArray();
        var threshold = Math.Max(
            MaxTableCellGapPoints,
            line.Rect.Height * 1.6);
        var cells = new List<(int Words, double Width)>();
        var count = 1;
        var left = ordered[0].Left;
        var right = ordered[0].Right;
        for (var i = 1; i < ordered.Length; i++)
        {
            var gap = ordered[i].Left - ordered[i - 1].Right;
            if (gap < threshold)
            {
                right = Math.Max(right, ordered[i].Right);
                count++;
                continue;
            }

            cells.Add((count, right - left));
            left = ordered[i].Left;
            right = ordered[i].Right;
            count = 1;
        }

        cells.Add((count, right - left));
        return cells;
    }

    /// <summary>
    /// 把列中心扩成列区间：以相邻列心距的一半为半宽，再用整行宽度兜底，
    /// 这样"窄的单元"仍能落进它所属的列。
    /// </summary>
    private static (double Left, double Right)[] InferColumnBounds(
        DocumentTextLine line,
        IReadOnlyList<double> centers)
    {
        var lineWidth = line.Rect.Width / Math.Max(1, centers.Count);
        var bounds = new (double Left, double Right)[centers.Count];
        for (var i = 0; i < centers.Count; i++)
        {
            var leftDistance = i == 0
                ? lineWidth
                : (centers[i] - centers[i - 1]) / 2;
            var rightDistance = i == centers.Count - 1
                ? lineWidth
                : (centers[i + 1] - centers[i]) / 2;
            bounds[i] = (centers[i] - leftDistance, centers[i] + rightDistance);
        }

        return bounds;
    }

    private static bool HasColumnGaps(DocumentTextLine line)
    {
        if (line.WordRects.Count < MinColumnarCells)
        {
            return false;
        }

        var ordered = line.WordRects
            .OrderBy(rect => rect.Left)
            .ToArray();
        var threshold = Math.Max(line.Rect.Height * 1.2, 8);
        for (var i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Left - ordered[i - 1].Right >= threshold)
            {
                return true;
            }
        }

        return false;
    }

    private static List<double> InferColumns(DocumentTextLine line)
    {
        var centers = new List<double>();
        var ordered = line.WordRects
            .OrderBy(rect => rect.Left)
            .ToArray();
        if (ordered.Length == 0)
        {
            return centers;
        }

        var threshold = Math.Max(line.Rect.Height * 1.2, 8);
        var groupStart = ordered[0].Left;
        var groupEnd = ordered[0].Right;
        for (var i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Left - groupEnd >= threshold)
            {
                centers.Add((groupStart + groupEnd) / 2);
                groupStart = ordered[i].Left;
                groupEnd = ordered[i].Right;
                continue;
            }

            groupEnd = Math.Max(groupEnd, ordered[i].Right);
        }

        centers.Add((groupStart + groupEnd) / 2);
        return centers;
    }

    /// <summary>
    /// 这一行命中了几个推断出来的列。判定用"某个词的横向范围与列区间有实质重叠"
    /// （≥ 词宽 50% 或 6 点），而不是"词中心离列中心多近"：
    /// 后者用 line.Rect.Width 当容差，单个长词（章节标题"Introduction"）的容差
    /// 会大到同时命中两列，于是标题被当成表格行吸进列对齐区域。
    /// </summary>
    private static int CountColumnsHit(
        DocumentTextLine line,
        IReadOnlyList<(double Left, double Right)> columns)
    {
        const double minimumOverlap = 6;
        var hits = 0;
        foreach (var (left, right) in columns)
        {
            foreach (var word in line.WordRects)
            {
                var overlap = Math.Min(word.Right, right) - Math.Max(word.Left, left);
                if (overlap <= 0)
                {
                    continue;
                }

                var required = Math.Min(minimumOverlap, Math.Max(0, word.Width) / 2);
                if (overlap >= required)
                {
                    hits++;
                    break;
                }
            }
        }

        return hits;
    }

    /// <summary>把彼此在纵向与横向上都接近的矩形合并成一个外接矩形。</summary>
    internal static IReadOnlyList<ScreenRect> Merge(
        IReadOnlyList<ScreenRect> rects,
        double verticalTolerance)
    {
        var remaining = rects.ToList();
        var result = new List<ScreenRect>();
        while (remaining.Count > 0)
        {
            var seed = remaining[0];
            remaining.RemoveAt(0);
            var changed = true;
            while (changed)
            {
                changed = false;
                for (var i = remaining.Count - 1; i >= 0; i--)
                {
                    var candidate = remaining[i];
                    if (!IsNear(seed, candidate, verticalTolerance))
                    {
                        continue;
                    }

                    seed = ScreenRect.FromBounds(
                        Math.Min(seed.Left, candidate.Left),
                        Math.Min(seed.Top, candidate.Top),
                        Math.Max(seed.Right, candidate.Right),
                        Math.Max(seed.Bottom, candidate.Bottom));
                    remaining.RemoveAt(i);
                    changed = true;
                }
            }

            result.Add(seed);
        }

        return result;
    }

    private static bool IsNear(
        ScreenRect a,
        ScreenRect b,
        double verticalTolerance)
    {
        var verticalGap = Math.Max(0, Math.Max(a.Top, b.Top) - Math.Min(a.Bottom, b.Bottom));
        var horizontalOverlap =
            Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        // 表格的竖框线常常与横框线正好在角上相接：此时横向重叠是 0（或负的线宽），
        // 必须按"相接"而不是"不相交"处理，否则全网格表永远合并不成一个区域。
        return verticalGap <= verticalTolerance && horizontalOverlap >= -0.5;
    }
}
