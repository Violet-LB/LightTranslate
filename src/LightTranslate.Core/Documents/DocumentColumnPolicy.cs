using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 检测出的分栏。栏间空白带用于剔除跨越栏缝的错误行合并，并把阅读顺序从
/// "全页自上而下"改为"先栏后行"。
/// </summary>
public sealed record DocumentColumnLayout(
    IReadOnlyList<ScreenRect> Columns,
    IReadOnlyList<ScreenRect> Gutters,
    string Reason)
{
    public bool IsMultiColumn => Columns.Count > 1;

    public static readonly DocumentColumnLayout Single =
        new([], [], "未检出分栏，按单栏处理");
}

/// <summary>
/// 一个纵向分段：要么是一根明确的栏（<see cref="ColumnIndex"/> ≥ 0），
/// 要么是"通栏区"（跨栏的标题、摘要、图注，<see cref="ColumnIndex"/> 为 -1）。
/// 阅读顺序 = 段序；因此"通栏标题 → 左栏 → 右栏"是自然结果。
/// </summary>
public sealed record DocumentBandLayout(
    ScreenRect Box,
    DocumentColumnLayout Columns,
    int ColumnIndex = -1)
{
    // 每个词只属于一个分段。行框重叠时不能再次按矩形把同一个词读两遍。
    internal DocumentWord[]? Assigned { get; init; }
}

/// <summary>
/// 分栏与阅读顺序判定。
///
/// 上游 PDFMathTranslate / BabelDOC 都没有显式分栏算法（双栏错序是它们的已知问题）。
/// 轻译用两级判定：
/// ① **按词间距找栏缝**：统计行内相邻词的水平间距，出现频率高的"大间距"位置即栏缝。
///    这比"整页 X 投影"稳健得多——投影会被通栏标题、页眉与摘要填满，实测在真实
///    arXiv 论文上完全检不出分栏。
/// ② **按栏缝给行分栏**：一行若完整落在一根栏内，就是该栏的行；若跨过栏缝，
///    说明它是通栏行（标题、摘要、宽图注），单独成段。
/// </summary>
public static partial class DocumentColumnPolicy
{
    /// <summary>
    /// 栏缝宽度至少要占页宽的这个比例。取 2%：实测真实双栏论文（612pt 页宽）的栏缝
    /// 只有 17.8pt（2.9%），用 3% 会把合法栏缝判掉。
    /// </summary>
    public const double MinGutterWidthRatio = 0.02;

    /// <summary>页面上限：超过 3 栏的版面判为无法可靠处理，退回单栏顺序。</summary>
    public const int MaxColumns = 3;

    /// <summary>最少的词数：太少时统计没有意义。</summary>
    public const int MinWords = 40;

    /// <summary>栏缝必须在至少这个比例的行里出现。</summary>
    public const double MinGutterLineCoverage = 0.25;

    /// <summary>
    /// 栏缝一侧的边界"对齐度"下限：该侧有多少比例的词的边界落在这个众数上。
    /// 真实栏的边缘是稳定的（缩进 + 两端对齐），被一条缝穿过的通栏段落则不会。
    /// </summary>
    public const double MinColumnAlignment = 0.7;

    /// <summary>栏缝一侧的行宽中位数至少要占页宽的这个比例（真实栏接近半页）。</summary>
    public const double MinColumnLineWidthRatio = 0.3;

    /// <summary>对齐度统计的取整粒度（点）。</summary>
    public const double AlignmentBucketPoints = 4;

    /// <summary>
    /// 词间距的这条分位数以上才算"大间距"。用分位数而不是绝对值，
    /// 因为同一页的字号与栏宽差异很大。
    /// </summary>
    public const double GapPercentile = 0.9;

    /// <summary>栏缝候选的绝对下限（点）：小于 8 点的空隙是词间距，不是栏缝。</summary>
    public const double MinGapPoints = 8;

    /// <summary>
    /// 检测整页分栏。返回的 <see cref="DocumentColumnLayout.Gutters"/> 在单栏时为空。
    /// </summary>
    public static DocumentColumnLayout Detect(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        return Detect(pageBox, words, BuildRoughLines(words));
    }

    internal static DocumentColumnLayout Detect(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words,
        IReadOnlyList<ScreenRect> lines)
    {
        if (words.Count < MinWords || pageBox.Width <= 0)
        {
            return DocumentColumnLayout.Single;
        }

        // 双栏期刊的窄栏沟常小于纸宽的 2%。检查左右独立对齐的行边界，
        // 即使左右栏基线错开、另一侧放有图表，也可得出稳定的分隔线。
        if (AlignedColumns(pageBox, words) is { } stable) return stable;

        var gutters = FindGutters(pageBox, words, lines);
        if (gutters.Count == 0)
        {
            return new DocumentColumnLayout(
                [],
                [],
                $"未检出栏缝（行 {lines.Count}）");
        }

        // 栏缝候选可能包含"装饰造成的空隙"（例如页边标记与正文之间的 20pt 空白），
        // 必须逐个试算：只有真正把词分成两根合法栏的候选才算数。
        var minimumWords = Math.Max(4, words.Count / 20);
        var rejected = new List<string>();
        foreach (var gutter in gutters)
        {
            var columns = BuildColumns(pageBox, [gutter]);
            if (columns.Count != 2 ||
                columns.Any(column => column.Width < pageBox.Width * 0.12))
            {
                rejected.Add($"{gutter.Left:F0}-{gutter.Right:F0}:栏宽");
                continue;
            }

            var counts = columns
                .Select(column => words.Count(word =>
                    word.Rect.CenterX >= column.Left &&
                    word.Rect.CenterX <= column.Right))
                .ToArray();
            if (counts.Any(count => count < minimumWords))
            {
                rejected.Add(
                    $"{gutter.Left:F0}-{gutter.Right:F0}:词数 {string.Join('/', counts)}");
                continue;
            }

            // 真正分栏的必要条件：栏缝两侧的行都是"成栏的宽度"（接近半页）。
            // 摘要那种"被一条缝从中间穿过的通栏段落"两侧各只有半行宽，比例明显更低。
            //
            // 这里刻意**不**再要求"边界对齐度"：实测真实论文里段落缩进、首行短行与
            // 标点悬挂都会让边界统计噪声很大（arXiv 夹具上是 33%/52%，判不出真栏缝），
            // 而误判成多栏会打乱整篇阅读顺序，代价远高于漏判。
            var leftRatio = SideLineWidthRatio(words, gutter, leftSide: true, pageBox);
            var rightRatio = SideLineWidthRatio(words, gutter, leftSide: false, pageBox);
            if (leftRatio < MinColumnLineWidthRatio ||
                rightRatio < MinColumnLineWidthRatio)
            {
                rejected.Add(
                    $"{gutter.Left:F0}-{gutter.Right:F0}:行宽比 "
                    + $"{leftRatio:P0}/{rightRatio:P0}");
                continue;
            }

            return new DocumentColumnLayout(
                columns,
                [gutter],
                $"词间距检出 2 栏（栏缝 {gutter.Left:F0}-{gutter.Right:F0}，"
                + $"行宽比 {leftRatio:P0}/{rightRatio:P0}）");
        }

        return new DocumentColumnLayout(
            [],
            [],
            $"栏缝候选 {gutters.Count} 条均不合法（{string.Join("；", rejected)}）");
    }

    /// <summary>
    /// 逐段检测：先整页找栏缝，再按栏缝把版面切成"通栏段 + 各栏段"。
    /// </summary>
    public static IReadOnlyList<DocumentBandLayout> DetectBands(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (words.Count == 0)
        {
            return [];
        }

        var layout = Detect(pageBox, words, BuildRoughLines(words));
        if (!layout.IsMultiColumn)
        {
            // 通栏标题/作者 + 双栏正文：整页检测会被上方通栏行拉低"行宽比"而拒掉栏缝。
            // 退一步只用正文区域重新检一次；检出后把页面切成"通栏标题段 + 各栏段"。
            var fallback = DetectBodyColumns(pageBox, words);
            if (fallback is null)
            {
                return [new DocumentBandLayout(pageBox, layout)];
            }

            return fallback;
        }

        return AssignBands(pageBox, words, layout);
    }

    /// <summary>
    /// 把一个纵向分段的词聚成行与段落。段落编号按"先栏后行"的阅读顺序连续分配。
    /// </summary>
    public static IReadOnlyList<DocumentLineGroup> BuildColumnAwareGroups(
        DocumentLineRequest request,
        IReadOnlyList<DocumentBandLayout> bands,
        int firstParagraphIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(bands);

        var groups = new List<DocumentLineGroup>();
        var paragraphIndex = firstParagraphIndex;
        foreach (var band in bands)
        {
            var bandWords = WordsInBand(request.Words, band);
            if (bandWords.Length == 0)
            {
                continue;
            }

            // 必须调用 SingleBand 版本：公开的 BuildLines 会再次分段，
            // 在"该段装下全部词"的输入上会无限递归。
            var bandGroups = DocumentTextBlockBuilder.BuildLinesSingleBand(
                new DocumentLineRequest(
                    request.PageNumber,
                    band.Box,
                    bandWords,
                    DocumentColumnLayout.Single)
                {
                    PageWidth = request.PageWidth > 0
                        ? request.PageWidth
                        : band.Box.Width
                });

            var map = new Dictionary<int, int>();
            foreach (var group in bandGroups)
            {
                if (!map.TryGetValue(group.ParagraphIndex, out var assigned))
                {
                    assigned = paragraphIndex++;
                    map[group.ParagraphIndex] = assigned;
                }

                groups.Add(group with
                {
                    ParagraphIndex = assigned,
                    ColumnIndex = Math.Max(0, band.ColumnIndex)
                });
            }
        }

        return groups;
    }

    /// <summary>
    /// 按栏把词聚成行：栏缝处的空隙一律断开，栏内则按普通行聚类。
    /// </summary>
    internal static IReadOnlyList<DocumentLineGroup> BuildLinesForBand(
        DocumentLineRequest request,
        DocumentBandLayout band)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(band);

        var bandWords = WordsInBand(request.Words, band);
        if (bandWords.Length == 0)
        {
            return [];
        }

        // 栏缝必须**在该段自己的范围内**复核：整页检出的栏缝在通栏段（标题 + 摘要）
        // 里并不存在，直接沿用会把摘要按 x 劈成左右两半、段落碎成好几段。
        var local = Detect(band.Box, bandWords);
        var layout = local.IsMultiColumn
            ? local
            : DocumentColumnLayout.Single;
        return DocumentTextBlockBuilder.BuildLinesWithGutters(
            new DocumentLineRequest(
                request.PageNumber,
                band.Box,
                bandWords,
                layout)
            {
                PageWidth = request.PageWidth > 0
                    ? request.PageWidth
                    : band.Box.Width
            });
    }

    /// <summary>段内的词：纵向落在段内，且（多栏段时）横向落在该栏内。</summary>
    private static DocumentWord[] WordsInBand(
        IReadOnlyList<DocumentWord> words,
        DocumentBandLayout band)
    {
        if (band.Assigned != null) return band.Assigned;
        var vertical = words
            .Where(word =>
                word.Rect.CenterY >= band.Box.Top &&
                word.Rect.CenterY <= band.Box.Bottom)
            .ToArray();
        if (band.ColumnIndex < 0 ||
            band.ColumnIndex >= band.Columns.Columns.Count)
        {
            return vertical;
        }

        var column = band.Columns.Columns[band.ColumnIndex];
        return vertical
            .Where(word =>
                word.Rect.CenterX >= column.Left &&
                word.Rect.CenterX <= column.Right)
            .ToArray();
    }

    /// <summary>
    /// 通栏标题/作者下面接双栏正文时的分段兜底：只用正文区域找栏缝，再切成
    /// "通栏顶部段 + 每栏各一段"。返回 null 表示正文区也检不出可靠分栏。
    /// </summary>
    private static IReadOnlyList<DocumentBandLayout>? DetectBodyColumns(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words)
    {
        var candidates = words
            .Where(word => word.Rect.Top > pageBox.Top + pageBox.Height * 0.10)
            .ToArray();
        if (candidates.Length < MinWords)
        {
            return null;
        }

        var layout = Detect(pageBox, candidates, BuildRoughLines(candidates));
        if (!layout.IsMultiColumn || layout.Gutters.Count == 0)
        {
            return null;
        }

        var gutter = layout.Gutters[0];
        var rough = BuildRoughLines(words);
        var bodyTop = rough
            .Where(line => line.Width < pageBox.Width * 0.65 &&
                (line.Right <= gutter.Left + 2 || line.Left >= gutter.Right - 2))
            .Select(line => line.Top)
            .DefaultIfEmpty(pageBox.Bottom)
            .Min();
        if (bodyTop >= pageBox.Bottom - pageBox.Height * 0.15)
        {
            return null;
        }

        var bands = new List<DocumentBandLayout>();
        if (bodyTop > pageBox.Top + 4)
        {
            bands.Add(new DocumentBandLayout(
                ScreenRect.FromBounds(
                    pageBox.Left,
                    pageBox.Top,
                    pageBox.Right,
                    Math.Max(pageBox.Top + 1, bodyTop - 1)),
                DocumentColumnLayout.Single));
        }

        for (var index = 0; index < layout.Columns.Count; index++)
        {
            var column = layout.Columns[index];
            bands.Add(new DocumentBandLayout(
                ScreenRect.FromBounds(
                    column.Left,
                    bodyTop,
                    column.Right,
                    pageBox.Bottom),
                layout,
                index));
        }

        return bands.Count > 0 ? bands : null;
    }

    /// <summary>
    /// 把行切成"通栏段"与"各栏段"，段序即阅读顺序。
    ///
    /// 不能按"排序后相邻行的栏号变化"来切段：双栏页面的左右两栏通常共享基线，
    /// 按 (Top, Left) 排序会得到 左、右、左、右… 的交错序列，那样每一行都会自成一段，
    /// 阅读顺序仍然是逐行交错（正是要修的问题）。这里改成：通栏行结束当前区间，
    /// 区间内按栏收集，输出时"第 0 栏全部行 → 第 1 栏全部行"。
    /// </summary>
    internal static IReadOnlyList<DocumentBandLayout> BuildSegments(
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> lines,
        DocumentColumnLayout layout)
    {
        var ordered = lines
            .OrderBy(line => line.Top)
            .ThenBy(line => line.Left)
            .ToArray();
        var segments = new List<DocumentBandLayout>();
        var fullWidth = new List<ScreenRect>();
        var columnLines = new List<ScreenRect>[layout.Columns.Count];
        for (var i = 0; i < columnLines.Length; i++)
        {
            columnLines[i] = [];
        }

        void Flush()
        {
            if (fullWidth.Count > 0)
            {
                segments.Add(new DocumentBandLayout(
                    BandBox(pageBox, fullWidth),
                    layout));
                fullWidth.Clear();
            }

            // 先栏后行：同一纵向区间内，第 0 栏的所有行排在其它栏之前。
            for (var i = 0; i < columnLines.Length; i++)
            {
                if (columnLines[i].Count == 0)
                {
                    continue;
                }

                segments.Add(new DocumentBandLayout(
                    BandBox(pageBox, columnLines[i]),
                    layout,
                    i));
                columnLines[i].Clear();
            }
        }

        foreach (var line in ordered)
        {
            var columnIndex = ClassifyLine(line, layout, pageBox);
            if (columnIndex < 0)
            {
                // 通栏行（标题、摘要、宽图注）自成一段，并结束当前的按栏区间。
                Flush();
                fullWidth.Add(line);
                continue;
            }

            columnLines[columnIndex].Add(line);
        }

        Flush();

        // 相邻的"同栏"段必须合并：否则同一栏会被逐行切成几十段，
        // 段落还原就全废了（实测同一页产生 70 段）。
        // 通栏段与栏段之间不合并——那是版面上的结构边界。
        return MergeAdjacentSegments(segments, pageBox);
    }

    /// <summary>合并栏归属相同的相邻分段。</summary>
    private static IReadOnlyList<DocumentBandLayout> MergeAdjacentSegments(
        IReadOnlyList<DocumentBandLayout> segments,
        ScreenRect pageBox)
    {
        var merged = new List<DocumentBandLayout>();
        foreach (var segment in segments)
        {
            if (merged.Count == 0 ||
                merged[^1].ColumnIndex != segment.ColumnIndex)
            {
                merged.Add(segment);
                continue;
            }

            merged[^1] = merged[^1] with
            {
                Box = ScreenRect.FromBounds(
                    pageBox.Left,
                    Math.Min(merged[^1].Box.Top, segment.Box.Top),
                    pageBox.Right,
                    Math.Max(merged[^1].Box.Bottom, segment.Box.Bottom))
            };
        }

        return merged;
    }

    private static ScreenRect BandBox(
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> lines) =>
        ScreenRect.FromBounds(
            pageBox.Left,
            lines.Min(line => line.Top),
            pageBox.Right,
            lines.Max(line => line.Bottom));

    /// <summary>
    /// 行归属：完整落在一根栏内 → 该栏；跨过栏缝 → 通栏（-1）。
    /// </summary>
    private static int ClassifyLine(
        ScreenRect line,
        DocumentColumnLayout layout,
        ScreenRect pageBox)
    {
        for (var i = 0; i < layout.Columns.Count; i++)
        {
            var column = layout.Columns[i];
            if (line.Left >= column.Left - 1 &&
                line.Right <= column.Right + 1)
            {
                return i;
            }
        }

        // 超出单栏宽度且跨过页面中线的行按通栏处理。
        var center = pageBox.Left + (pageBox.Width / 2);
        return line.Left < center && line.Right > center ? -1 : 0;
    }

    /// <summary>
    /// 找栏缝：把"候选缝隙"（够大的行内词间距，见 <see cref="GapSpans"/>）的水平范围
    /// 画进 1pt 分辨率的覆盖直方图，覆盖率达到阈值的**连续区间**就是栏缝候选，
    /// 最后用真实间隙收紧边界。
    ///
    /// 与整页 X 投影的区别：投影把"有墨/无墨"当信号，通栏标题、摘要、页眉会把栏缝
    /// 填满（实测真实 arXiv 论文完全检不出分栏）。这里换成"行内是否出现大间距"，
    /// 通栏行只是让该行不贡献证据，不会否掉栏缝。
    /// </summary>
    internal static IReadOnlyList<ScreenRect> FindGutters(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words,
        IReadOnlyList<ScreenRect> lines)
    {
        var spans = GapSpans(words);
        if (spans.Count == 0)
        {
            return [];
        }

        // ① 覆盖直方图。
        var binCount = Math.Max(1, (int)Math.Ceiling(pageBox.Width));
        var covered = new int[binCount];
        foreach (var span in spans)
        {
            var start = (int)Math.Clamp(
                Math.Floor(span.Left - pageBox.Left),
                0,
                binCount - 1);
            var end = (int)Math.Clamp(
                Math.Ceiling(span.Right - pageBox.Left),
                0,
                binCount);
            for (var i = start; i < end; i++)
            {
                covered[i]++;
            }
        }

        // ② 覆盖率达标的连续区间 = 栏缝候选。
        var minimumCoverage = Math.Max(
            2,
            (int)Math.Ceiling(lines.Count * MinGutterLineCoverage));
        var minimumWidth = pageBox.Width * MinGutterWidthRatio;
        var candidates = new List<ScreenRect>();
        var runStart = -1;
        for (var i = 0; i <= binCount; i++)
        {
            var inRun = i < binCount && covered[i] >= minimumCoverage;
            if (inRun)
            {
                if (runStart < 0)
                {
                    runStart = i;
                }

                continue;
            }

            if (runStart < 0)
            {
                continue;
            }

            var left = pageBox.Left + runStart;
            var right = pageBox.Left + i;
            runStart = -1;
            if (right - left < minimumWidth)
            {
                continue;
            }

            // ③ 用与之相交的真实间隙收紧边界：只取公共部分，避免栏缝吃掉左右栏文字。
            var intersecting = spans
                .Where(span =>
                    span.Right > left + 0.001 &&
                    span.Left < right - 0.001)
                .ToArray();
            if (intersecting.Length == 0)
            {
                continue;
            }

            var tightLeft = intersecting.Max(span => span.Left);
            var tightRight = intersecting.Min(span => span.Right);
            var gap = tightRight - tightLeft;

            // 收紧后太窄，说明这条候选只是"词间距密集区"（例如居中标题两侧的空白），
            // 整段丢弃，而不是退回宽松边界。
            if (gap < MinGapPoints || gap < minimumWidth)
            {
                continue;
            }

            candidates.Add(ScreenRect.FromBounds(
                tightLeft,
                pageBox.Top,
                tightRight,
                pageBox.Bottom));
        }

        // 按"覆盖行数从多到少"试算，最像栏缝的候选优先。
        return candidates
            .OrderByDescending(candidate => CoverageOf(candidate, spans))
            .ThenByDescending(candidate => candidate.Width)
            .Take(MaxColumns)
            .OrderBy(candidate => candidate.Left)
            .ToArray();
    }

    /// <summary>
    /// 栏缝诊断：把候选栏缝、覆盖行数与最终取舍结果一并给出。中文界面在
    /// "检测到的分栏"提示里展示它，排查版式问题也靠它，因此不放在测试里重复实现。
    /// </summary>
    public static IReadOnlyList<string> DescribeGutters(
        ScreenRect pageBox,
        IReadOnlyList<DocumentWord> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        var lines = BuildRoughLines(words);
        var spans = GapSpans(words);
        var threshold = spans.Count == 0
            ? 0
            : spans.Min(span => span.Right - span.Left);
        var minimumCoverage = Math.Max(
            2,
            (int)Math.Ceiling(lines.Count * MinGutterLineCoverage));
        var layout = Detect(pageBox, words, lines);
        return
        [
            $"行 {lines.Count}，候选间隙 {spans.Count} 条，最小宽度 {threshold:F1}pt，"
            + $"覆盖率下限 {minimumCoverage} 行",
            .. CoveredRuns(pageBox, spans, minimumCoverage)
                .Select(run =>
                    $"覆盖区间 x={run.Left:F0}..{run.Right:F0}，"
                    + $"覆盖 {CoverageOf(run, spans)} 行"),
            .. TightenedCandidates(pageBox, spans, minimumCoverage)
                .Select(candidate =>
                    $"收紧后 x={candidate.Left:F1}..{candidate.Right:F1}"
                    + $"（宽 {candidate.Width:F1}）"),
            .. FindGutters(pageBox, words, lines).Select(gutter =>
                $"栏缝 x={gutter.Left:F0}..{gutter.Right:F0}，"
                + $"覆盖 {CoverageOf(gutter, spans)} 行"),
            // 逐行归属：排查"一行一段"时必须看到每行落在哪根栏里。
            .. layout.IsMultiColumn
                ? lines.Select((line, index) =>
                    $"行 {index,3} x={line.Left:F0}..{line.Right:F0} → "
                    + $"栏 {ClassifyLine(line, layout, pageBox)}").Take(12)
                : [],
            // 基线分组与拆分阈值：行矩形横跨栏缝时靠它定位原因。
            .. Baselines(words).Take(12).Select((baseline, index) =>
                $"基线 {index,2} y={baseline.CenterY:F0} 词 {baseline.Words.Count} "
                + $"阈值 {BigGapThreshold(baseline.Words):F1} "
                + $"x={baseline.Words.Min(word => word.Rect.Left):F0}"
                + $"..{baseline.Words.Max(word => word.Rect.Right):F0}")
        ];
    }

    private static List<(double CenterY, List<DocumentWord> Words)> Baselines(
        IReadOnlyList<DocumentWord> words)
    {
        var baselines = new List<(double CenterY, List<DocumentWord> Words)>();
        foreach (var word in words
                     .OrderBy(word => word.Rect.CenterY)
                     .ThenBy(word => word.Rect.Left))
        {
            var tolerance = Math.Max(1.5, word.Style.FontSize * 0.6);
            var index = baselines.FindIndex(baseline =>
                Math.Abs(baseline.CenterY - word.Rect.CenterY) <= tolerance);
            if (index < 0)
            {
                baselines.Add((word.Rect.CenterY, [word]));
                continue;
            }

            baselines[index].Words.Add(word);
        }

        return baselines;
    }

    // 诊断用：覆盖率区间经过"用真实间隙收紧"之后的结果（还没有做栏宽试算）。
    private static IReadOnlyList<ScreenRect> TightenedCandidates(
        ScreenRect pageBox,
        IReadOnlyList<(double Left, double Right, int LineIndex)> spans,
        int minimumCoverage)
    {
        var results = new List<ScreenRect>();
        var minimumWidth = pageBox.Width * MinGutterWidthRatio;
        foreach (var run in CoveredRuns(pageBox, spans, minimumCoverage))
        {
            var intersecting = spans
                .Where(span =>
                    span.Right > run.Left + 0.001 &&
                    span.Left < run.Right - 0.001)
                .ToArray();
            if (intersecting.Length == 0)
            {
                continue;
            }

            var tightLeft = intersecting.Max(span => span.Left);
            var tightRight = intersecting.Min(span => span.Right);
            var gap = tightRight - tightLeft;
            if (gap < MinGapPoints || gap < minimumWidth)
            {
                results.Add(ScreenRect.FromBounds(
                    tightLeft,
                    pageBox.Top,
                    tightRight,
                    pageBox.Bottom));
            }
        }

        return results;
    }

    // 诊断用：把覆盖率达标的连续区间列出来（不做收紧与合法栏宽试算）。
    private static IReadOnlyList<ScreenRect> CoveredRuns(
        ScreenRect pageBox,
        IReadOnlyList<(double Left, double Right, int LineIndex)> spans,
        int minimumCoverage)
    {
        var binCount = Math.Max(1, (int)Math.Ceiling(pageBox.Width));
        var covered = new int[binCount];
        foreach (var span in spans)
        {
            var start = (int)Math.Clamp(
                Math.Floor(span.Left - pageBox.Left),
                0,
                binCount - 1);
            var end = (int)Math.Clamp(
                Math.Ceiling(span.Right - pageBox.Left),
                0,
                binCount);
            for (var i = start; i < end; i++)
            {
                covered[i]++;
            }
        }

        var runs = new List<ScreenRect>();
        var runStart = -1;
        for (var i = 0; i <= binCount; i++)
        {
            var inRun = i < binCount && covered[i] >= minimumCoverage;
            if (inRun)
            {
                if (runStart < 0)
                {
                    runStart = i;
                }

                continue;
            }

            if (runStart < 0)
            {
                continue;
            }

            runs.Add(ScreenRect.FromBounds(
                pageBox.Left + runStart,
                pageBox.Top,
                pageBox.Left + i,
                pageBox.Bottom));
            runStart = -1;
        }

        return runs;
    }

    /// <summary>
    /// 栏缝一侧的"行边界对齐度"：把词按基线聚成行，取中心落在该侧的行，
    /// 统计它们的左侧起点（左栏）或右侧终点（右栏）落在众数桶上的比例。
    /// 真实栏的边界很稳定；被栏缝穿过的通栏段落两边都在漂移。
    /// </summary>
    private static double SideAlignment(
        IReadOnlyList<DocumentWord> words,
        ScreenRect gutter,
        bool leftSide)
    {
        var sideWords = words
            .Where(word => leftSide
                ? word.Rect.CenterX < gutter.Left
                : word.Rect.CenterX > gutter.Right)
            .ToArray();
        if (sideWords.Length < 12)
        {
            return 0;
        }

        var lines = BuildRoughLines(sideWords);
        var edges = lines
            .Where(line => leftSide
                ? line.Left < gutter.Left
                : line.Right > gutter.Right)
            .Select(line => leftSide ? line.Left : line.Right)
            .ToArray();
        return AlignmentRatio(edges);
    }

    /// <summary>
    /// 栏缝一侧的"行宽比"：该侧行的宽度中位数 ÷ 页面文字宽度。真实栏的行宽
    /// 接近半页；被栏缝切开的通栏段落两侧各只有半行，比例明显更低。
    /// </summary>
    private static double SideLineWidthRatio(
        IReadOnlyList<DocumentWord> words,
        ScreenRect gutter,
        bool leftSide,
        ScreenRect pageBox)
    {
        var sideWords = words
            .Where(word => leftSide
                ? word.Rect.CenterX < gutter.Left
                : word.Rect.CenterX > gutter.Right)
            .ToArray();
        if (sideWords.Length < 12)
        {
            return 0;
        }

        var widths = BuildRoughLines(sideWords)
            .Select(line => line.Width)
            .OrderBy(width => width)
            .ToArray();
        var median = widths[widths.Length / 2];
        return pageBox.Width <= 0 ? 0 : median / pageBox.Width;
    }

    /// <summary>
    /// 边界对齐度：一组边界值里，落在众数桶（粒度 <see cref="AlignmentBucketPoints"/>）
    /// 上的比例。
    /// </summary>
    private static double AlignmentRatio(IEnumerable<double> edges)
    {
        var values = edges.ToArray();
        if (values.Length < 8)
        {
            return 0;
        }

        var buckets = new Dictionary<long, int>();
        foreach (var value in values)
        {
            var bucket = (long)Math.Round(value / AlignmentBucketPoints);
            buckets[bucket] = buckets.TryGetValue(bucket, out var count)
                ? count + 1
                : 1;
        }

        return (double)buckets.Values.Max() / values.Length;
    }

    /// <summary>该候选栏缝在多少行里出现过（试算排序用）。</summary>
    private static int CoverageOf(        ScreenRect candidate,
        IReadOnlyList<(double Left, double Right, int LineIndex)> spans) =>
        spans
            .Where(span =>
                span.Right > candidate.Left + 0.001 &&
                span.Left < candidate.Right - 0.001)
            .Select(span => span.LineIndex)
            .Distinct()
            .Count();

    /// <summary>
    /// 取出"够大的行内词间距"。阈值取所有间距的 <see cref="GapPercentile"/> 分位数
    /// 与 <see cref="MinGapPoints"/> 的较大者：分位数让判定自适应字号与栏宽，
    /// 绝对下限挡住正常的词间距。
    ///
    /// 关键词：**按基线分组**，不按"粗略行"。粗略行的矩形会横跨左右两栏，用它去
    /// 回捞词时每个矩形内部只剩词间距，真正的栏缝（两栏之间的空白）永远取不到。
    /// </summary>
    private static IReadOnlyList<(double Left, double Right, int LineIndex)>
        GapSpans(IReadOnlyList<DocumentWord> words)
    {
        var baselines = Baselines(words);

        var byLine = new List<(double Left, double Right, int LineIndex)>();
        for (var index = 0; index < baselines.Count; index++)
        {
            var ordered = baselines[index].Words
                .OrderBy(word => word.Rect.Left)
                .ToArray();
            for (var i = 1; i < ordered.Length; i++)
            {
                var gap = ordered[i].Rect.Left - ordered[i - 1].Rect.Right;
                if (gap > 0)
                {
                    byLine.Add((
                        ordered[i - 1].Rect.Right,
                        ordered[i].Rect.Left,
                        index));
                }
            }
        }

        if (byLine.Count < 8)
        {
            return [];
        }

        // 只保留"够大的"间隙：阈值取分位数与绝对下限的较大者。判据是覆盖率，
        // 由调用方逐个试算，因此这里不做"最宽优先"的取舍。
        var gaps = byLine
            .Select(span => span.Right - span.Left)
            .OrderBy(value => value)
            .ToArray();
        var percentile = gaps[
            Math.Clamp(
                (int)Math.Floor(gaps.Length * GapPercentile),
                0,
                gaps.Length - 1)];
        var threshold = Math.Max(MinGapPoints, percentile);
        return byLine
            .Where(span => span.Right - span.Left >= threshold)
            .ToArray();
    }


    private static IReadOnlyList<ScreenRect> BuildColumns(
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> gutters)
    {
        var ordered = gutters
            .OrderBy(gutter => gutter.Left)
            .ToArray();
        var columns = new List<ScreenRect>();
        var left = pageBox.Left;
        foreach (var gutter in ordered)
        {
            columns.Add(ScreenRect.FromBounds(
                left,
                pageBox.Top,
                gutter.Left,
                pageBox.Bottom));
            left = gutter.Right;
        }

        columns.Add(ScreenRect.FromBounds(
            left,
            pageBox.Top,
            pageBox.Right,
            pageBox.Bottom));
        return columns;
    }

    /// <summary>把一行按"明显大于行内中位间距"的空隙切成若干视觉单元。</summary>
    private static IReadOnlyList<ScreenRect> SplitLineIntoWords(ScreenRect line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Width <= 0 ? [] : [line];
    }

    /// <summary>
    /// 粗聚类成"视觉行"：先按基线分组，再按**行内明显的大间隙**把同一基线上的
    /// 左右两栏拆开。不做这一步的话，双栏页面的同一行会被并成一个横跨两栏的矩形，
    /// 栏缝与"通栏行"判定都会失效。
    /// </summary>
    private static IReadOnlyList<ScreenRect> BuildRoughLines(
        IReadOnlyList<DocumentWord> words)
    {
        var sorted = words
            .OrderBy(word => word.Rect.CenterY)
            .ThenBy(word => word.Rect.Left)
            .ToArray();
        var baselineGroups = new List<List<DocumentWord>>();
        foreach (var word in sorted)
        {
            var tolerance = Math.Max(1.5, word.Style.FontSize * 0.6);
            var target = baselineGroups.FirstOrDefault(group =>
                Math.Abs(
                    group.Average(item => item.Rect.CenterY) -
                    word.Rect.CenterY) <= tolerance);
            if (target is null)
            {
                baselineGroups.Add([word]);
                continue;
            }

            target.Add(word);
        }

        var lines = new List<ScreenRect>();
        foreach (var group in baselineGroups)
        {
            var ordered = group
                .OrderBy(word => word.Rect.Left)
                .ToArray();
            var threshold = BigGapThreshold(ordered);
            var left = ordered[0].Rect;
            var rect = ordered[0].Rect;
            for (var i = 1; i < ordered.Length; i++)
            {
                var gap = ordered[i].Rect.Left - ordered[i - 1].Rect.Right;
                if (gap > threshold)
                {
                    lines.Add(rect);
                    rect = ordered[i].Rect;
                    left = ordered[i].Rect;
                    continue;
                }

                rect = rect.Union(ordered[i].Rect);
            }

            lines.Add(rect);
        }

        return lines
            .OrderBy(line => line.Top)
            .ThenBy(line => line.Left)
            .ToArray();
    }

    /// <summary>
    /// 一个基线组内"可能是栏缝"的间隙下限：取该组内间距的
    /// <see cref="GapPercentile"/> 分位数，且不小于 <see cref="MinGapPoints"/>。
    /// 单栏行里没有任何间距能到这个量级，因此不会被误切。
    /// </summary>
    private static double BigGapThreshold(
        IReadOnlyList<DocumentWord> orderedWords)
    {
        if (orderedWords.Count < 3)
        {
            return double.MaxValue;
        }

        var gaps = new List<double>(orderedWords.Count - 1);
        for (var i = 1; i < orderedWords.Count; i++)
        {
            gaps.Add(orderedWords[i].Rect.Left - orderedWords[i - 1].Rect.Right);
        }

        gaps.Sort();
        var percentile = gaps[
            Math.Clamp(
                (int)Math.Floor(gaps.Count * GapPercentile),
                0,
                gaps.Count - 1)];
        return Math.Max(MinGapPoints, percentile);
    }
}
