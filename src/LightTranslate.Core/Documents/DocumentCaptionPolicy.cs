using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 图注 / 表注 / 表内说明行的判定。
///
/// 判定顺序固定为：表内说明行 → 表注 → 图注。前两者只看起始词表，图注在词表之外还要求
/// 紧贴图或表，避免把正文里以 "Figure 1 shows ..." 开头的句子误判成图注。
/// 这里是唯一实现，抽取层与 Markdown 读取层都必须调用它。
/// </summary>
public static partial class DocumentCaptionPolicy
{
    /// <summary>图注起始词（英文 + 中文）。数字必须是独立记号，避免匹配 "Tableau"。</summary>
    private const string FigurePrefixPattern =
        @"^(?:fig(?:ure)?s?\.?|图|圖)\s*\.?\s*(?:\d+|[IVXLC]+|[一二三四五六七八九十]+)\b";

    private const string TablePrefixPattern =
        @"^(?:tables?|tab\.?|表)\s*\.?\s*(?:\d+|[IVXLC]+|[一二三四五六七八九十]+)\b";

    private const string TableNotePrefixPattern =
        @"^(?:note[s]?|source[s]?|注|备注|注：|注:|资料来源|数据来源|来源)\s*[:：.]";

    /// <summary>图注与它说明的图/表之间的最大垂直距离（点）。</summary>
    public const double MaxCaptionDistancePoints = 48;

    /// <summary>图注最大字符数；超过这个长度更可能是引用它的正文。</summary>
    public const int MaxCaptionLength = 600;

    /// <summary>
    /// 图注最多允许的句数。取 4：真实学术图注常为 3–4 句，3 会把它们判成正文；
    /// 真正的"引用图的正文段落"由 <see cref="MaxCaptionLength"/> 与几何邻居规则兜住。
    /// </summary>
    public const int MaxCaptionSentences = 4;

    [GeneratedRegex(FigurePrefixPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FigurePrefix();

    [GeneratedRegex(TablePrefixPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TablePrefix();

    [GeneratedRegex(TableNotePrefixPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TableNotePrefix();

    /// <summary>文本是否以图注词表开头（只看词表，不做几何与长度判定）。</summary>
    public static bool HasFigurePrefix(string text) =>
        !string.IsNullOrWhiteSpace(text) && FigurePrefix().IsMatch(text.TrimStart());

    /// <summary>文本是否以表注词表开头（只看词表）。</summary>
    public static bool HasTablePrefix(string text) =>
        !string.IsNullOrWhiteSpace(text) && TablePrefix().IsMatch(text.TrimStart());

    /// <summary>单列流水线：Markdown 读取与表格单元格判定用它，不需要几何信息。</summary>
    public static CaptionVerdict ClassifyText(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return CaptionVerdict.NotCaption;
        }

        if (TableNotePrefix().IsMatch(trimmed))
        {
            return new CaptionVerdict(
                DocumentBlockKind.TableNote,
                true,
                "以表内说明前缀开头（Note./Source:/注：）");
        }

        if (TablePrefix().IsMatch(trimmed))
        {
            return new CaptionVerdict(
                DocumentBlockKind.TableCaption,
                true,
                "以表注前缀开头（Table N / 表 N）");
        }

        if (FigurePrefix().IsMatch(trimmed))
        {
            return new CaptionVerdict(
                DocumentBlockKind.FigureCaption,
                true,
                "以图注前缀开头（Figure N / Fig. N / 图 N）");
        }

        return CaptionVerdict.NotCaption;
    }

    /// <summary>
    /// 完整判定。
    /// </summary>
    /// <param name="text">块的原文文本。</param>
    /// <param name="rect">块的矩形。</param>
    /// <param name="fontSize">块的字号。</param>
    /// <param name="bodyFontSize">全文档正文的众数字号；null 表示未知。</param>
    /// <param name="neighbors">同页的其他版面块（图、表、公式等）。</param>
    public static CaptionVerdict Classify(
        string text,
        ScreenRect rect,
        double fontSize,
        double? bodyFontSize,
        IReadOnlyList<DocumentNeighbor>? neighbors = null)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return CaptionVerdict.NotCaption;
        }

        if (trimmed.Length > MaxCaptionLength)
        {
            return new CaptionVerdict(
                DocumentBlockKind.Body,
                false,
                $"长度 {trimmed.Length} 超过图注上限 {MaxCaptionLength}，判为正文");
        }

        // 1) 表内说明行：只看前缀。表内说明天然可能是多句（"注：…。单位…。样本数…。"），
        //    因此句数上限不适用于它，只有长度上限仍然生效。
        if (TableNotePrefix().IsMatch(trimmed))
        {
            return new CaptionVerdict(
                DocumentBlockKind.TableNote,
                true,
                "以表内说明前缀开头（Note./Source:/注：）");
        }

        if (CountSentences(trimmed) > MaxCaptionSentences)
        {
            return new CaptionVerdict(
                DocumentBlockKind.Body,
                false,
                $"句子数超过 {MaxCaptionSentences}，判为正文");
        }

        // 2) 表注：前缀 + 紧贴表格（有表格邻居时更严格；没有表格邻居时也接受，
        //    因为表格可能由纯文字构成而被判成正文）。
        if (TablePrefix().IsMatch(trimmed))
        {
            if (HasGeometry(neighbors) &&
                !IsAdjacentTo(rect, neighbors, DocumentBlockKind.Table))
            {
                return new CaptionVerdict(
                    DocumentBlockKind.Body,
                    false,
                    "以表注前缀开头，但附近没有表格区域，判为正文");
            }

            return new CaptionVerdict(
                DocumentBlockKind.TableCaption,
                true,
                "以表注前缀开头且紧贴表格");
        }

        // 3) 图注：前缀 + 紧贴图或表。
        if (FigurePrefix().IsMatch(trimmed))
        {
            if (HasGeometry(neighbors) &&
                !IsAdjacentTo(rect, neighbors, DocumentBlockKind.Figure))
            {
                return new CaptionVerdict(
                    DocumentBlockKind.Body,
                    false,
                    "以图注前缀开头，但附近没有图块，判为正文");
            }

            if (bodyFontSize is > 0 &&
                fontSize > bodyFontSize.Value * 1.35)
            {
                return new CaptionVerdict(
                    DocumentBlockKind.FigureCaption,
                    true,
                    "以图注前缀开头且紧贴图块（字号偏大，已记录）");
            }

            return new CaptionVerdict(
                DocumentBlockKind.FigureCaption,
                true,
                "以图注前缀开头且紧贴图块");
        }

        return CaptionVerdict.NotCaption;
    }

    /// <summary>
    /// 该块是否位于某个表格区域内部（表内文字一律不翻译）。
    /// </summary>
    public static bool IsInsideAny(
        ScreenRect rect,
        IReadOnlyList<ScreenRect>? regions) =>
        regions is not null &&
        regions.Any(region => Contains(region, rect));

    private static bool Contains(ScreenRect outer, ScreenRect inner)
    {
        const double tolerance = 1.5;
        return inner.Left >= outer.Left - tolerance &&
               inner.Right <= outer.Right + tolerance &&
               inner.Top >= outer.Top - tolerance &&
               inner.Bottom <= outer.Bottom + tolerance;
    }

    // 邻居列表为空说明调用方没有版面信息（例如 Markdown 路径），此时不做几何否决。
    private static bool HasGeometry(IReadOnlyList<DocumentNeighbor>? neighbors) =>
        neighbors is { Count: > 0 };

    private static bool IsAdjacentTo(
        ScreenRect rect,
        IReadOnlyList<DocumentNeighbor>? neighbors,
        DocumentBlockKind kind)
    {
        if (neighbors is null || neighbors.Count == 0)
        {
            return false;
        }

        foreach (var neighbor in neighbors)
        {
            if (neighbor.Kind != kind)
            {
                continue;
            }

            if (!OverlapsHorizontally(rect, neighbor.Rect, 0.5))
            {
                continue;
            }

            var gap = rect.Top >= neighbor.Rect.Bottom
                ? rect.Top - neighbor.Rect.Bottom
                : neighbor.Rect.Top - rect.Bottom;
            if (gap <= MaxCaptionDistancePoints)
            {
                return true;
            }
        }

        return false;
    }

    private static bool OverlapsHorizontally(
        ScreenRect a,
        ScreenRect b,
        double minRatio)
    {
        var overlap =
            Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
        if (overlap <= 0)
        {
            return false;
        }

        var shorter = Math.Min(a.Width, b.Width);
        return shorter <= 0 || overlap / shorter >= minRatio;
    }

    /// <summary>
    /// 粗略句数统计：句末标点后跟空白或结尾，且该标点不是缩写里的点。
    /// 中文句号按单字符计。
    ///
    /// 缩写过滤是必需的："Fig. 1. (e.g. 25 µs)" 会被朴素统计算成 3 句，
    /// "Note. All values are mean ± s.d. n = 5." 会被算成 4 句，两者都会把
    /// 正常图注/表注顶过 <see cref="MaxCaptionSentences"/> 而退化成正文。
    /// </summary>
    internal static int CountSentences(string text) =>
        CountSentences(text, stripCaptionLabel: true);

    /// <summary>
    /// 句数统计。<paramref name="stripCaptionLabel"/> 为 true 时先去掉
    /// "Figure 1." / "Table 2:" 这类编号标签——标签不是句子，但它的句点后面
    /// 常跟大写字母，凭缩写规则过滤不掉（实测真实图注
    /// "Figure 1. A syndrome … operations." 因此被算成 4 句而判成正文）。
    /// </summary>
    internal static int CountSentences(
        string text,
        bool stripCaptionLabel)
    {
        var body = stripCaptionLabel
            ? StripCaptionLabel(text)
            : text;
        var count = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var current = body[i];
            if (current is not ('.' or '!' or '?' or '。' or '！' or '？'))
            {
                continue;
            }

            var isLast = i == body.Length - 1;
            var nextIsSpaceOrEnd =
                isLast || char.IsWhiteSpace(body[i + 1]);
            if (!nextIsSpaceOrEnd)
            {
                continue;
            }

            if (current != '.' || !LooksLikeAbbreviationDot(body, i))
            {
                count++;
            }
        }

        return Math.Max(1, count);
    }

    /// <summary>
    /// 去掉图注/表注/表内说明的编号标签（"Figure 1."、"Fig. 2:"、"表 1."、"Note."），
    /// 返回正文部分。只剥离开头这一段，不动正文内容。
    /// </summary>
    internal static string StripCaptionLabel(string text)
    {
        var trimmed = (text ?? string.Empty).TrimStart();
        foreach (var pattern in new[]
                 {
                     FigurePrefix(), TablePrefix(), TableNotePrefix()
                 })
        {
            var match = pattern.Match(trimmed);
            if (!match.Success)
            {
                continue;
            }

            var rest = trimmed[match.Length..].TrimStart();
            // 标签后必须紧跟标点（"." / ":" / "："）才认为它是标签；
            // 否则可能是 "Figure 1 shows …" 这种正文引用，不能剥。
            if (rest.Length == 0 ||
                rest[0] is not ('.' or ':' or '：' or '、' or '-' or '—'))
            {
                continue;
            }

            return rest.TrimStart('.', ':', '：', '、', '-', '—').TrimStart();
        }

        return trimmed;
    }

    /// <summary>
    /// 该句点是否属于缩写。两种可明确识别的形状：
    /// ① 后面（跳过空白）是单个字母加句点（"e.g." / "i.e."）；
    /// ② 后面（跳过空白）是小写字母或数字："s.d. and" / "Fig. 1." / "e.g. 25 µs"
    /// 都属于这种。句末标点后面几乎不会紧跟小写字母或数字，因此宁可少算一句。
    /// </summary>
    private static bool LooksLikeAbbreviationDot(string text, int index)
    {
        var next = index + 1;
        while (next < text.Length && char.IsWhiteSpace(text[next]))
        {
            next++;
        }

        if (next >= text.Length)
        {
            return false;
        }

        var following = text[next];
        if (!char.IsLower(following) && !char.IsAsciiDigit(following))
        {
            return false;
        }

        return next + 1 >= text.Length || text[next + 1] == '.';
    }
}
