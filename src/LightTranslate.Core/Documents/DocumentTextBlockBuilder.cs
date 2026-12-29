using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 行聚类的输入。
/// </summary>
public sealed record DocumentLineRequest(
    int PageNumber,
    ScreenRect PageBox,
    IReadOnlyList<DocumentWord> Words,
    DocumentColumnLayout Columns)
{
    /// <summary>
    /// 页面宽度（点）。表格判定要按"单元宽度 ÷ 页宽"区分表格单元与正文长句，
    /// 而"行宽"在短行上会给出错误参照。0 表示未知。
    /// </summary>
    public double PageWidth { get; init; }
}

/// <summary>一行及其所属段落的编号（同一段落的行共享 <see cref="ParagraphIndex"/>）。</summary>
public sealed record DocumentLineGroup(
    DocumentTextLine Line,
    int ParagraphIndex,
    int ColumnIndex);

/// <summary>
/// 词 → 行 → 段落。PDF 没有段落语义，这里只做三步聚类：
/// ① 基线相近的词并成一行；② 行距不超过 1.45 倍行高的相邻行并成一段；
/// ③ 跨栏缝的行不允许并段。段落文本由 <see cref="BuildParagraphText"/> 合并，
/// 并只在"行末连字符"这一种可明确识别的情况下拼接断词。
/// </summary>
public static class DocumentTextBlockBuilder
{
    /// <summary>同一行的基线容差 = 字号 × 该系数。</summary>
    public const double BaselineToleranceRatio = 0.6;

    /// <summary>行距上限 = 行高 × 该系数。</summary>
    public const double ParagraphGapRatio = 1.45;

    /// <summary>
    /// 同一行内两个词之间的水平间隔超过该值（字号倍数）时补一个空格。
    ///
    /// 取值必须小：PdfPig 的 <c>GetWords()</c> 已经按真实空格切过词，所以相邻两个词
    /// 之间绝大多数情况本就该有空格；0.35（约 3.5pt @10pt 正文）会把正常的词间距
    /// 判成"连续"，把整句粘成一个词（实测 arXiv 论文出现
    /// "Socialscientistswhostudythenews" 这类粘连）。这里取 0.1，并接受
    /// <see cref="WordJoinTolerancePoints"/> 的绝对下限，避免连字符与斜体边界处漏空格。
    /// </summary>
    public const double WordJoinToleranceRatio = 0.1;

    /// <summary>同上判定的绝对下限（点）：小于 0.4pt 的间隔按"连续"处理。</summary>
    public const double WordJoinTolerancePoints = 0.4;

    /// <summary>竖排判定的宽高比上限：宽度 ÷ 高度 小于该值才可能是竖排字形。</summary>
    public const double MaxUprightAspectRatio = 0.5;

    /// <summary>竖排判定的高度上限：字高超过字号 × 该值才算旋转/竖排。</summary>
    public const double MaxUprightHeightRatio = 2.5;

    public static IReadOnlyList<DocumentLineGroup> BuildLines(
        DocumentLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 通栏标题 + 分栏正文的版面必须先分段再按栏聚类，否则左右栏会逐行交错。
        // 单段或词数不足时退回整页聚类，行为与旧版一致。
        var bands = request.Columns is { IsMultiColumn:true, Gutters.Count:1 }
            ? DocumentColumnPolicy.AssignBands(request.PageBox, request.Words, request.Columns)
            : DocumentColumnPolicy.DetectBands(request.PageBox, request.Words);
        if (bands.Count > 0)
        {
            var needBands = bands.Any(band => band.Columns.IsMultiColumn) ||
                bands.Count > 1;
            if (needBands)
            {
                var groups = DocumentColumnPolicy.BuildColumnAwareGroups(request, bands);
                if (groups.Count > 0) return groups;
            }
        }

        return BuildLinesSingleBand(request);
    }

    /// <summary>
    /// 按给定分栏把词聚成行：**栏缝处的空隙一律断开**（不再靠分位数阈值去猜哪条缝
    /// 是栏缝），栏内则按普通行聚类。阅读顺序为"先栏后行"。
    /// </summary>
    internal static IReadOnlyList<DocumentLineGroup> BuildLinesWithGutters(
        DocumentLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return BuildLinesCore(request, request.Columns.IsMultiColumn
            ? request.Columns.Gutters
            : []);
    }

    /// <summary>
    /// 是否是竖排/旋转成竖长条的文字块。判据：宽度不足高度的 <see cref="MaxUprightAspectRatio"/>，
    /// 且高度明显超过字号（正常的单个字符不会既高又窄）。
    /// </summary>
    internal static bool IsVerticallyRotated(DocumentWord word)
    {
        var rect = word.Rect;
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return false;
        }

        if (rect.Height <= rect.Width * MaxUprightAspectRatio)
        {
            return false;
        }

        var fontSize = word.Style.FontSize > 0
            ? word.Style.FontSize
            : rect.Width;
        return rect.Height > fontSize * MaxUprightHeightRatio;
    }

    /// <summary>
    /// 估算文本在给定字号下的排版宽度（点）。CJK 按 1.0 em、其余按 0.52 em 计——
    /// 排版与导出都要用它判断"译文放不放得下"，因此只在这里实现一次。
    /// </summary>
    public static double MeasureTextWidth(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0)
        {
            return 0;
        }

        double characters = 0;
        foreach (var value in text)
        {
            characters += IsCjk(value) ? 1.0 : 0.52;
        }

        return characters * fontSize;
    }

    /// <summary>按给定宽度折行后的行数（至少 1 行）。</summary>
    public static int CountWrappedLines(
        string text,
        double fontSize,
        double maxWidth)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0 || maxWidth <= 0)
        {
            return 1;
        }

        return Math.Max(
            1,
            (int)Math.Ceiling(MeasureTextWidth(text, fontSize) / maxWidth));
    }

    /// <summary>按字符宽度折行；英文尽量在空格处断开，CJK 可任意换行。</summary>
    public static IReadOnlyList<string> WrapText(
        string text,
        double fontSize,
        double maxWidth)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text))
        {
            return lines;
        }

        if (fontSize <= 0 || maxWidth <= 0)
        {
            lines.Add(text);
            return lines;
        }

        var current = new System.Text.StringBuilder();
        var currentWidth = 0.0;
        var lastBreak = -1;
        foreach (var value in text)
        {
            if (value == '\n')
            {
                lines.Add(current.ToString());
                current.Clear();
                currentWidth = 0;
                lastBreak = -1;
                continue;
            }

            var width = (IsCjk(value) ? 1.0 : 0.52) * fontSize;
            if (currentWidth + width > maxWidth && current.Length > 0)
            {
                if (!IsCjk(value) && lastBreak > 0)
                {
                    // 英文尽量按词断开：把最后一个空格之后的部分挪到下一行。
                    var tail = current.ToString()[lastBreak..].TrimStart();
                    current.Length = lastBreak;
                    lines.Add(current.ToString().TrimEnd());
                    current.Clear();
                    current.Append(tail);
                    currentWidth = MeasureTextWidth(tail, fontSize);
                }
                else
                {
                    lines.Add(current.ToString());
                    current.Clear();
                    currentWidth = 0;
                }

                lastBreak = -1;
            }

            current.Append(value);
            currentWidth += width;
            if (value == ' ')
            {
                lastBreak = current.Length;
            }
        }

        if (current.Length > 0)
        {
            lines.Add(current.ToString());
        }

        return lines;
    }

    /// <summary>
    /// 只做"整页同一种栏式"的聚类，**不会**再分段。分栏策略在按栏/按带聚类时必须调用
    /// 它：调用公开的 <see cref="BuildLines"/> 会再次进入分段路径，形成无限递归。
    /// </summary>
    internal static IReadOnlyList<DocumentLineGroup> BuildLinesSingleBand(
        DocumentLineRequest request) =>
        BuildLinesCore(request, []);

    /// <summary>
    /// 行聚类的核心：按基线分组 → 在栏缝处断开 → 段落合并 → "先栏后行"排序。
    /// </summary>
    private static IReadOnlyList<DocumentLineGroup> BuildLinesCore(
        DocumentLineRequest request,
        IReadOnlyList<ScreenRect> gutters)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Words.Count == 0)
        {
            return [];
        }

        var buckets = new List<List<DocumentWord>>();
        var rotated = 0;
        foreach (var word in request.Words
                     .OrderBy(word => word.Rect.CenterY)
                     .ThenBy(word => word.Rect.Left))
        {
            // 竖排/旋转文字（arXiv 左侧的 "arXiv:1711.xxxx" 印章）不能进横向行聚类：
            // 它的字形框是竖长条，按基线并入正文行后既污染文本（实测正文里出现
            // "l2 … u … J"）又把整行字号顶到 20pt。几何判据不依赖 PDF 的
            // TextOrientation——旋转过的字符可能仍被报成 Horizontal。
            if (IsVerticallyRotated(word))
            {
                rotated++;
                continue;
            }

            var tolerance = Math.Max(
                1.5,
                word.Style.FontSize * BaselineToleranceRatio);
            var target = buckets.FirstOrDefault(bucket =>
                Math.Abs(BucketBaseline(bucket) - word.Rect.CenterY) <= tolerance);
            if (target is null)
            {
                buckets.Add([word]);
                continue;
            }

            target.Add(word);
        }

        _ = rotated;

        var lines = new List<(DocumentTextLine Line, int Column)>();
        foreach (var bucket in buckets)
        {
            var segments = SplitByGutters(bucket, gutters);
            for (var i = 0; i < segments.Count; i++)
            {
                lines.Add((
                    BuildLine(
                        request.PageNumber,
                        segments[i],
                        request.PageWidth),
                    ColumnOf(segments[i], gutters)));
            }
        }

        // 先栏后行：第 0 栏的全部行排在其它栏之前，栏内自上而下。
        var ordered = lines
            .OrderBy(item => item.Column)
            .ThenBy(item => item.Line.Rect.Top)
            .ThenBy(item => item.Line.Rect.Left)
            .ToArray();

        var groups = new List<DocumentLineGroup>();
        var paragraphIndex = -1;
        DocumentTextLine? previous = null;
        var previousColumn = -1;
        foreach (var (line, column) in ordered)
        {
            var startNew = previous is null ||
                column != previousColumn ||
                line.Rect.Top - previous.Rect.Bottom >
                    Math.Max(previous.Rect.Height, line.Rect.Height) * ParagraphGapRatio;
            if (startNew)
            {
                paragraphIndex++;
            }

            groups.Add(new DocumentLineGroup(line, paragraphIndex, column));
            previous = line;
            previousColumn = column;
        }

        return groups;
    }

    /// <summary>
    /// 把一个基线组按栏缝切成若干段：跨越栏缝的空隙一律断开（这是栏的物理边界，
    /// 不能用分位数阈值去猜）。单栏时返回原样。
    /// </summary>
    private static IReadOnlyList<List<DocumentWord>> SplitByGutters(
        List<DocumentWord> bucket,
        IReadOnlyList<ScreenRect> gutters)
    {
        if (gutters.Count == 0 || bucket.Count <= 1)
        {
            return [bucket];
        }

        var ordered = bucket
            .OrderBy(word => word.Rect.Left)
            .ToArray();
        var segments = new List<List<DocumentWord>>();
        var current = new List<DocumentWord> { ordered[0] };
        for (var i = 1; i < ordered.Length; i++)
        {
            if (CrossesGutter(ordered[i - 1].Rect, ordered[i].Rect, gutters))
            {
                segments.Add(current);
                current = [];
            }

            current.Add(ordered[i]);
        }

        segments.Add(current);
        return segments;
    }

    private static int ColumnOf(
        List<DocumentWord> words,
        IReadOnlyList<ScreenRect> gutters)
    {
        if (gutters.Count == 0 || words.Count == 0)
        {
            return 0;
        }

        var center = words.Average(word => word.Rect.CenterX);
        var column = 0;
        foreach (var gutter in gutters.OrderBy(item => item.Left))
        {
            if (center > gutter.Right)
            {
                column++;
            }
        }

        return column;
    }

    private static bool CrossesGutter(
        ScreenRect previous,
        ScreenRect current,
        IReadOnlyList<ScreenRect> gutters)
    {
        foreach (var gutter in gutters)
        {
            if (previous.Right <= gutter.Left && current.Left >= gutter.Right)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 把同段落的行合并成段落文本。
    /// </summary>
    public static string BuildParagraphText(IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new System.Text.StringBuilder();
        foreach (var raw in lines)
        {
            var text = (raw ?? string.Empty).Trim();
            if (text.Length == 0)
            {
                continue;
            }

            if (builder.Length == 0)
            {
                builder.Append(text);
                continue;
            }

            var previous = builder[^1];

            // 行末连字符：只有"后面是小写字母、且下一行开头这个记号本身不含连字符"
            // 时才是被排版拆开的词（includ- + ing → including）。
            // "state-" + "of-the-art" 是自带连字符的复合词被换行切开，吃掉连字符会写成
            // "stateof-the-art"；"$\alpha$-" + "2" 由"首字符是小写字母"这一条挡掉。
            if (previous == '-' &&
                char.IsLower(text[0]) &&
                !StartsWithHyphenatedCompound(text) && !IsCompoundEnding(text))
            {
                builder.Length -= 1;
                builder.Append(text);
                continue;
            }

            if (!NeedsSpace(previous, text[0]))
            {
                builder.Append(text);
                continue;
            }

            builder.Append(' ').Append(text);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 下一行开头的第一个记号自带连字符（"of-the-art"）时，说明换行处的连字符属于
    /// 复合词本身，不能当作断词符吃掉。
    /// </summary>
    private static bool IsCompoundEnding(string text)
    {
        var stop=0;
        while(stop<text.Length && char.IsAsciiLetter(text[stop]))stop++;
        return text[..stop] is "level" or "based" or "specific" or "dimensional" or "wise" or "stage"
            or "induced" or "driven" or "free" or "aware" or "conditioned" or "agnostic" or "dependent"
            or "independent" or "supervised" or "shot" or "scale" or "trained" or "tuned" or "tuning"
            or "related" or "modal" or "model" or "class" or "fold";
    }

    private static bool StartsWithHyphenatedCompound(string text)
    {
        var end = text.IndexOfAny([' ', '\t']);
        var token = end < 0 ? text : text[..end];
        return token.Contains('-', StringComparison.Ordinal);
    }

    /// <summary>
    /// 相邻两个字符之间是否需要补空格。中日韩字符与全角标点之间不补。
    /// </summary>
    public static bool NeedsSpace(char previous, char next)
    {
        if (char.IsWhiteSpace(previous) || char.IsWhiteSpace(next))
        {
            return false;
        }

        if (IsCjk(previous) || IsCjk(next))
        {
            return false;
        }

        // 行末开括号/连字符/斜杠后面不补空格：跨行的 URL、路径、范围表达式。
        if (previous is '(' or '[' or '{' or '/' or '\\' or '-' or '—' or '\u2013')
        {
            return false;
        }

        if (next is ')' or ']' or '}' or ',' or '.' or ';' or ':' or '%' or '?' or '!' or '\'' or '’')
        {
            return false;
        }

        return true;
    }

    public static bool IsCjk(char value) =>
        value >= '\u2e80' && value <= '\u9fff' ||
        value >= '\uf900' && value <= '\ufaff' ||
        value >= '\uff00' && value <= '\uffef' ||
        value >= '\u3000' && value <= '\u303f';

    private static double BucketBaseline(List<DocumentWord> bucket) =>
        bucket.Average(word => word.Rect.CenterY);

    private static DocumentTextLine BuildLine(
        int pageNumber,
        List<DocumentWord> words,
        double pageWidth)
    {
        var ordered = words
            .OrderBy(word => word.Rect.Left)
            .ToArray();
        var rect = ordered[0].Rect;
        foreach (var word in ordered.Skip(1))
        {
            rect = rect.Union(word.Rect);
        }

        var style = ordered[0].Style with
        {
            FontSize = ordered.Max(word => word.Style.FontSize),
            Bold = ordered.Count(word => word.Style.Bold) > ordered.Length / 2,
            Italic = ordered.Count(word => word.Style.Italic) > ordered.Length / 2,
            Monospace = ordered.Count(word => word.Style.Monospace) > ordered.Length / 2
        };

        var builder = new System.Text.StringBuilder();
        for (var i = 0; i < ordered.Length; i++)
        {
            var word = ordered[i];
            if (i > 0)
            {
                var gap = word.Rect.Left - ordered[i - 1].Rect.Right;
                var threshold = Math.Max(
                    WordJoinTolerancePoints,
                    style.FontSize * WordJoinToleranceRatio);
                if (gap > threshold &&
                    NeedsSpace(ordered[i - 1].Text[^1], word.Text[0]))
                {
                    builder.Append(' ');
                }
            }

            builder.Append(word.Text);
        }

        return new DocumentTextLine(
            pageNumber,
            builder.ToString(),
            rect,
            style,
            ordered.Select(word => word.Rect).ToArray())
        {
            PageWidth = pageWidth
        };
    }

    private static int SelectColumnIndex(DocumentLineRequest request)
    {
        if (!request.Columns.IsMultiColumn || request.Words.Count == 0)
        {
            return 0;
        }

        var center = request.Words.Average(word => word.Rect.CenterX);
        for (var i = 0; i < request.Columns.Columns.Count; i++)
        {
            var column = request.Columns.Columns[i];
            if (center >= column.Left && center <= column.Right)
            {
                return i;
            }
        }

        return 0;
    }

    private static bool IsColumnBreak(
        ScreenRect previous,
        ScreenRect current,
        DocumentColumnLayout columns)
    {
        if (!columns.IsMultiColumn)
        {
            return false;
        }

        foreach (var gutter in columns.Gutters)
        {
            var previousLeft = previous.CenterX < gutter.Left;
            var currentRight = current.CenterX > gutter.Right;
            var previousRight = previous.CenterX > gutter.Right;
            var currentLeft = current.CenterX < gutter.Left;
            if (previousLeft && currentRight || previousRight && currentLeft)
            {
                return true;
            }
        }

        return false;
    }
}
