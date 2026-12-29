using System.Text;
using System.Text.RegularExpressions;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 页眉 / 页脚 / 页码的识别与跳过。
///
/// 上游 PDFMathTranslate 会把每页的页眉、页脚与页码逐块送给模型：既浪费费用，
/// 又常把页码译成"第 3 页，共 10 页"之类的怪内容。轻译已有页面几何与块模型，
/// 可以在翻译前直接把这些块标记为 Skipped——不发送请求，导出时保留原文。
///
/// 判定顺序固定为：仅 PDF → 仅原本可翻译的正文类块 → 长度上限 → 落在页眉带/
/// 页脚带 → 跨页重复或整块是页码样式。保护规则：Title/Heading 一律不动；首页
/// 顶部字号明显大于正文的块按大标题保护；表格、图片、公式、参考文献等本来就
/// 跳过的类型，以及图注/表注（可能被误归一成相同文本）都不参与判定。
/// </summary>
public static partial class DocumentDecorationPolicy
{
    /// <summary>被本策略跳过的块统一使用这个中文原因。</summary>
    public const string SkipReason = "页眉/页脚或页码（跨页重复，不翻译）";

    /// <summary>页面顶部多少比例算页眉带（按块中心点的相对高度）。</summary>
    public const double TopBandRatio = 0.15;

    /// <summary>页面底部多少比例算页脚带（按块中心点的相对高度）。</summary>
    public const double BottomBandRatio = 0.12;

    /// <summary>候选块的最大字符数。真正的页眉/页脚/页码不会更长。</summary>
    public const int MaxDecorationLength = 80;

    /// <summary>归一化后的同一文本至少出现在多少页上，才算跨页重复。</summary>
    public const int MinRepeatPages = 3;

    /// <summary>
    /// 首页顶部字号达到正文字号这个倍数的块按"大标题"保护。
    /// 取 1.2：比块分类器的标题门槛（1.12）更严，宁可漏杀页眉也不误杀标题。
    /// </summary>
    public const double TitleFontRatio = 1.2;

    /// <summary>块中心点略微超出页面（PDF 常见）时仍然认作页眉/页脚带的容差。</summary>
    private const double BandTolerance = 0.02;

    /// <summary>纯阿拉伯数字页码："3"。</summary>
    private const string BareNumberPattern = @"^\d{1,4}\z";

    /// <summary>
    /// 标准罗马数字片段："iv"、"XIV"。必须符合书写规则——宽松的
    /// <c>[ivxlcdm]+</c> 会把 "civil"、"mild" 这类正文单词也当成页码。
    /// </summary>
    private const string RomanFragment =
        @"(?=[ivxlcdm])m{0,3}(?:cm|cd|d?c{0,3})(?:xc|xl|l?x{0,3})(?:ix|iv|v?i{0,3})";

    private const string RomanNumberPattern = @"^" + RomanFragment + @"\z";

    /// <summary>
    /// 带前缀的页码："Page 3"、"Page 3 of 10"、"p. 3"、"第 3 页"、
    /// "第3页，共10页"、"第3页/共10页"。中文页码的总页数前常同时出现标点与"共"，
    /// 因此分隔符与"共"分开处理。
    /// </summary>
    private const string PrefixedPageNumberPattern =
        @"^(?:page|p\.?|第)\s*(?:\d{1,4}|[一二三四五六七八九十百零〇]{1,4}|" +
        RomanFragment +
        @")\s*页?(?:\s*(?:of|/|\||[,，:：])?\s*共?\s*" +
        @"(?:\d{1,4}|[一二三四五六七八九十百零〇]{1,4})\s*页?)?\z";

    /// <summary>无前缀的当前页/总页数："3 / 10"、"3 of 10"。</summary>
    private const string RatioPageNumberPattern = @"^\d{1,4}\s*(?:/|\||of)\s*\d{1,4}\z";

    /// <summary>两侧可能出现的页码装饰字符（trim 用）。</summary>
    private static readonly char[] WrapperCharacters =
    [
        ' ', '\u00a0', '-', '–', '—', '~', '·', '.', ',',
        '(', ')', '[', ']', '（', '）', '【', '】'
    ];

    [GeneratedRegex(BareNumberPattern, RegexOptions.CultureInvariant)]
    private static partial Regex BareNumber();

    [GeneratedRegex(
        RomanNumberPattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RomanNumber();

    [GeneratedRegex(
        PrefixedPageNumberPattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PrefixedPageNumber();

    [GeneratedRegex(
        RatioPageNumberPattern,
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RatioPageNumber();

    /// <summary>
    /// 标记页眉 / 页脚 / 页码块为 Skipped。返回新的布局（布局不可变）；
    /// 没有可跳过的块时原样返回同一个实例。只处理 PDF，Markdown 原样返回。
    /// </summary>
    public static DocumentLayout Apply(DocumentLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout.Kind != DocumentKind.Pdf ||
            layout.Blocks.Count == 0 ||
            layout.Pages.Count == 0)
        {
            return layout;
        }

        var pages = new Dictionary<int, DocumentPageInfo>(layout.Pages.Count);
        var firstPageNumber = int.MaxValue;
        foreach (var page in layout.Pages)
        {
            if (page.PageNumber <= 0 || page.Height <= 0)
            {
                continue;
            }

            pages[page.PageNumber] = page;
            firstPageNumber = Math.Min(firstPageNumber, page.PageNumber);
        }

        if (pages.Count == 0 || firstPageNumber == int.MaxValue)
        {
            return layout;
        }

        var candidates = new List<DocumentBlock>();
        foreach (var block in layout.Blocks)
        {
            if (IsEligible(block, pages, layout, firstPageNumber))
            {
                candidates.Add(block);
            }
        }

        if (candidates.Count == 0)
        {
            return layout;
        }

        // 归一化文本 → 出现过的页码集合。数字归一后 "第 1 章" 与 "第 2 章"
        // 视为同一条页眉，避免页码/年份嵌在页眉里导致跨页重复判定失效。
        static string Key(DocumentBlock block)
        {
            // 同一页眉在双栏页与页码分离，在通栏页可能被抽成一行。
            var text = block.Text.Trim();
            var number = block.PageNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (text.Length>number.Length+10 && text.EndsWith(" "+number,StringComparison.Ordinal))
                text=text[..^(number.Length+1)];
            return NormalizeForRepeat(text);
        }
        var pagesByText = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (var block in candidates)
        {
            var normalized = Key(block);
            if (normalized.Length == 0)
            {
                continue;
            }

            if (!pagesByText.TryGetValue(normalized, out var numbers))
            {
                numbers = [];
                pagesByText[normalized] = numbers;
            }

            numbers.Add(block.PageNumber);
        }

        var updated = new List<DocumentBlock>();
        foreach (var block in candidates)
        {
            var repeated =
                pagesByText.TryGetValue(Key(block), out var numbers) &&
                numbers.Count >= MinRepeatPages;
            if (!repeated && !LooksLikePageNumber(block.Text))
            {
                continue;
            }

            updated.Add(block with
            {
                Status = DocumentBlockStatus.Skipped,
                SkipReason = SkipReason,
                Translation = null
            });
        }

        return updated.Count == 0
            ? layout
            : layout.WithBlocks(updated);
    }

    /// <summary>该块是否被本策略标记为页眉/页脚/页码跳过（供编排层统计数量）。</summary>
    public static bool IsDecorationSkip(DocumentBlock block) =>
        block.Status == DocumentBlockStatus.Skipped &&
        string.Equals(block.SkipReason, SkipReason, StringComparison.Ordinal);

    /// <summary>
    /// 整块文本是否是页码样式："3"、"- 3 -"、"(3)"、"iv"、"第 3 页"、
    /// "Page 3 of 10"、"3 / 10" 等。只做文本判定，位置由 <see cref="Apply"/> 负责。
    /// </summary>
    public static bool LooksLikePageNumber(string text)
    {
        var trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxDecorationLength)
        {
            return false;
        }

        if (BareNumber().IsMatch(trimmed) || RomanNumber().IsMatch(trimmed))
        {
            return true;
        }

        // "- 3 -"、"(3)"、"· iv ·"：去掉两侧装饰后再看一次。
        var wrapped = trimmed.Trim(WrapperCharacters);
        if (!string.Equals(wrapped, trimmed, StringComparison.Ordinal) &&
            (BareNumber().IsMatch(wrapped) || RomanNumber().IsMatch(wrapped)))
        {
            return true;
        }

        return PrefixedPageNumber().IsMatch(trimmed) ||
            RatioPageNumber().IsMatch(trimmed);
    }

    /// <summary>是否是页眉/页脚候选：原本可翻译的正文类块、够短、落在上下带内。</summary>
    private static bool IsEligible(
        DocumentBlock block,
        IReadOnlyDictionary<int, DocumentPageInfo> pages,
        DocumentLayout layout,
        int firstPageNumber)
    {
        // 只处理尚未处理的块：已跳过、已翻译、失败的一律不动。
        // 已跳过的类型（表格/图片/代码/公式/参考文献）也不动；标题类一律保护；
        // 图注/表注不参与——它们的编号被归一后可能与其他图注"重复"。
        if (block.Status != DocumentBlockStatus.Pending ||
            DocumentBlockClassifier.IsSkipped(block.Kind) ||
            block.Kind is DocumentBlockKind.Title or
                DocumentBlockKind.Heading or
                DocumentBlockKind.FigureCaption or
                DocumentBlockKind.TableCaption or
                DocumentBlockKind.TableNote)
        {
            return false;
        }

        var text = block.Text.Trim();
        if (text.Length == 0 || text.Length > MaxDecorationLength)
        {
            return false;
        }

        if (!pages.TryGetValue(block.PageNumber, out var page))
        {
            return false;
        }

        var relativeCenter =
            (block.Rect.CenterY - page.MediaBox.Top) / page.Height;
        var inTopBand =
            relativeCenter >= -BandTolerance &&
            relativeCenter <= TopBandRatio;
        var inBottomBand =
            relativeCenter >= 1 - BottomBandRatio &&
            relativeCenter <= 1 + BandTolerance;
        if (!inTopBand && !inBottomBand)
        {
            return false;
        }

        // 首页顶部的大标题/作者行：字号明显大于正文时一律保护，宁可漏杀页眉，
        // 也不能把文档标题跳过（真实论文首页标题常与后续页眉同文）。
        if (inTopBand &&
            block.PageNumber == firstPageNumber &&
            layout.BodyFontSize > 0 &&
            block.Style.FontSize > 0 &&
            block.Style.FontSize >= layout.BodyFontSize * TitleFontRatio)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// 跨页重复的归一化：去掉空白、把连续数字折叠成一个 '#'、统一小写。
    /// 保留标点与字母，避免把"同样短的两句话"过度合并。
    /// </summary>
    private static string NormalizeForRepeat(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var value in text)
        {
            if (char.IsWhiteSpace(value))
            {
                continue;
            }

            if (char.IsDigit(value))
            {
                if (builder.Length == 0 || builder[^1] != '#')
                {
                    builder.Append('#');
                }

                continue;
            }

            builder.Append(char.ToLowerInvariant(value));
        }

        return builder.ToString();
    }
}
