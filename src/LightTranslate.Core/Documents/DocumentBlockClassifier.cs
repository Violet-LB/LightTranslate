using System.Text.RegularExpressions;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>块的判定输入。</summary>
public sealed record DocumentBlockClassificationRequest(
    int PageNumber,
    string Text,
    ScreenRect Rect,
    DocumentBlockStyle Style,
    DocumentColumnLayout Columns,
    IReadOnlyList<DocumentTableRegion> TableRegions,
    IReadOnlyList<DocumentNeighbor> Neighbors,
    double BodyFontSize,
    double PageWidth);

/// <summary>
/// 块类型判定。判定顺序在 <see cref="Classify"/> 里固定，避免各处各写一套：
/// 代码 → 参考文献 → 表格区域 → 公式 → 图注 → 表注 → 标题 → 列表 → 正文。
/// </summary>
public static partial class DocumentBlockClassifier
{
    /// <summary>正文栏宽的判定：块宽至少要有页面宽度的这个比例才算"正文级"宽度。</summary>
    public const double BodyWidthRatio = 0.45;

    /// <summary>标题的字号门槛 = 正文字号 × 该系数。</summary>
    public const double HeadingFontRatio = 1.12;

    /// <summary>列表项的字号门槛：不超过正文的这个倍数。</summary>
    public const double ListItemMaxFontRatio = 1.1;

    private const string ReferencePattern =
        @"^(?:\[\d{1,3}\]|\(\d{1,3}\)|\d{1,3}\.\s+[A-Z])";

    private const string BulletPattern =
        @"^(?:[-•·▪◦*–—]|\(?\d{1,2}[.)]|[a-z][.)]|[ivxlc]{1,4}[.)])\s";

    /// <summary>数字/字母列表项的首个词：命中它说明 "1. Introduction" 是章节标题或列表项。</summary>
    private const string ListItemWordPattern =
        @"^(?:introduction|background|overview|motivation|related|method|methods|" +
        @"methodology|approach|experiment|experiments|results|result|discussion|" +
        @"conclusion|conclusions|summary|abstract|appendix|references|" +
        @"引言|绪论|背景|概述|方法|相关|实验|结果|讨论|结论|总结|附录|参考文献)$";

    [GeneratedRegex(ReferencePattern, RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex(BulletPattern, RegexOptions.CultureInvariant)]
    private static partial Regex Bullet();

    [GeneratedRegex(ListItemWordPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ListItemWord();

    public static DocumentBlockKind Classify(
        DocumentBlockClassificationRequest request)
    {
        var text = (request.Text ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return DocumentBlockKind.Body;
        }

        var fontSize = request.Style.FontSize;

        // ① 代码：等宽字体，或重缩进的块。
        if (request.Style.Monospace)
        {
            return DocumentBlockKind.Code;
        }

        // ② 表格区域内的文字：整块不翻译（含数字与表头）。
        if (request.TableRegions.Count > 0 &&
            request.TableRegions.Any(region =>
                region.Rect.Contains(request.Rect)))
        {
            return DocumentBlockKind.Table;
        }

        // ③ 图注 / 表注：词表 + 几何。
        var caption = DocumentCaptionPolicy.Classify(
            text,
            request.Rect,
            fontSize,
            request.BodyFontSize > 0 ? request.BodyFontSize : null,
            request.Neighbors);
        if (caption.IsCaption)
        {
            return caption.Kind;
        }

        // ④ 公式块：整行几乎都是数学字体时由抽取层标记为 Monospace=false + 极小字号，
        //    这里只能靠"短、含大量数学符号、无句末标点"兜底。
        if (LooksLikeFormulaLine(text, fontSize, request.BodyFontSize))
        {
            return DocumentBlockKind.Formula;
        }

        // ⑤ 参考文献条目。
        if (Reference().IsMatch(text) &&
            !IsNumberedListItem(text) &&
            request.BodyFontSize > 0 &&
            fontSize <= request.BodyFontSize * 0.98)
        {
            return DocumentBlockKind.Reference;
        }

        // ⑥ 标题：字号明显大于正文，或短且居中且字号不小于正文。
        //    项目符号行即使字号大也是列表内容，交给下面的列表规则。
        if (request.BodyFontSize > 0 &&
            fontSize >= request.BodyFontSize * HeadingFontRatio &&
            text.Length <= 200 &&
            !HasSymbolBullet(text) &&
            DocumentCaptionPolicy.CountSentences(text) <= 2)
        {
            return DocumentBlockKind.Heading;
        }

        // ⑦ 列表项。
        if (Bullet().IsMatch(text) ||
            text.StartsWith('•'))
        {
            return request.BodyFontSize > 0 &&
                   fontSize > request.BodyFontSize * ListItemMaxFontRatio
                ? DocumentBlockKind.Body
                : DocumentBlockKind.ListItem;
        }

        return DocumentBlockKind.Body;
    }

    /// <summary>是否是不翻译的块类型。</summary>
    public static bool IsSkipped(DocumentBlockKind kind) => kind switch
    {
        DocumentBlockKind.Table => true,
        DocumentBlockKind.Figure => true,
        DocumentBlockKind.Code => true,
        DocumentBlockKind.Formula => true,
        DocumentBlockKind.Reference => true,
        DocumentBlockKind.Author or DocumentBlockKind.AuthorNote => true,
        _ => false
    };

    /// <summary>不翻译的中文原因，直接展示给用户。</summary>
    public static string SkipReasonFor(DocumentBlockKind kind) => kind switch
    {
        DocumentBlockKind.Author or DocumentBlockKind.AuthorNote => "保留署名与单位原文",
        DocumentBlockKind.Table => "表格数据不翻译",
        DocumentBlockKind.Figure => "图片不翻译",
        DocumentBlockKind.Code => "代码块不翻译",
        DocumentBlockKind.Formula => "公式不翻译",
        DocumentBlockKind.Reference => "参考文献条目不翻译",
        _ => string.Empty
    };

    /// <summary>
    /// "1. Introduction" 与 "12. Smith J., et al." 的前缀同形，但前者是章节标题/列表项。
    /// 只有裸数字编号（<c>N. X</c>，X 为大写字母）需要消歧；方括号与圆括号编号不受影响。
    /// </summary>
    private static bool IsNumberedListItem(string text)
    {
        var trimmed = text.TrimStart();
        var digits = 0;
        while (digits < trimmed.Length && char.IsAsciiDigit(trimmed[digits]))
        {
            digits++;
        }

        if (digits == 0 || digits > 3 ||
            digits >= trimmed.Length || trimmed[digits] != '.')
        {
            return false;
        }

        var index = digits + 1;
        while (index < trimmed.Length && trimmed[index] == ' ')
        {
            index++;
        }

        if (index >= trimmed.Length || !char.IsUpper(trimmed[index]))
        {
            return false;
        }

        var rest = trimmed[index..];
        var space = rest.IndexOf(' ');
        var firstWord = (space < 0 ? rest : rest[..space])
            .TrimEnd('.', ',', ':', ';');
        if (firstWord.Length == 0)
        {
            return false;
        }

        if (ListItemWord().IsMatch(firstWord))
        {
            return true;
        }

        // 非拉丁词（中文标题、拼音等）：真正的参考文献不会是"单个非拉丁词 + 标点"。
        return !char.IsAscii(firstWord[0]);
    }

    /// <summary>项目符号（区别于 "1." 这种编号，后者也可能是章节标题）。</summary>
    private static bool HasSymbolBullet(string text) =>
        text.Length > 0 &&
        text[0] is '-' or '•' or '·' or '▪' or '◦' or '*' or '–' or '—';

    /// <summary>
    /// 看起来像独立公式行：短、几乎不含句末标点、且含**强算子**。
    ///
    /// 强算子只收"几乎只出现在公式里"的符号：<c>= ≤ ≥ ≈ ∝ ∑ ∫ √</c>。
    /// <c>±</c>、<c>−</c>、<c>×</c>、<c>·</c>、希腊字母都不算——它们大量出现在正文的
    /// 单位与量测描述里（实测 "0.12 ± 0.03%, under a repetition rate of (380ns)−1 …"），
    /// 算作强算子会让整行被跳过翻译。
    /// </summary>
    internal static bool LooksLikeFormulaLine(
        string text,
        double fontSize,
        double bodyFontSize)
    {
        if (text.Length == 0 || text.Length > 160)
        {
            return false;
        }

        if (text.Contains(". ", StringComparison.Ordinal) ||
            text.EndsWith('.') && text.Count(c => c == ' ') > 12)
        {
            return false;
        }

        var mathSymbols = 0;
        var strongOperators = 0;
        foreach (var value in text)
        {
            switch (value)
            {
                case '=' or '≤' or '≥' or '≈' or '∝' or '∑' or '∫' or '√':
                    mathSymbols++;
                    strongOperators++;
                    break;
                case '±' or '+' or '−' or '-' or '/' or '<' or '>' or
                    '∞' or '∂' or '∇' or '×' or '·' or '⟨' or '⟩' or
                    'α' or 'β' or 'γ' or 'δ' or 'θ' or 'λ' or 'μ' or
                    'σ' or 'ω' or 'Ω' or 'ψ' or 'ϕ' or 'φ' or
                    '†' or '‡':
                    mathSymbols++;
                    break;
                default:
                    break;
            }
        }

        // 完整叙述句中的样本量、批大小或 p 值也带等号。不要把整句跳过。
        if (strongOperators >= 1)
        {
            return !DisplayEquationPolicy.IsProseWithMeasurement(text);
        }

        // 只有弱符号时的窄条件：短、字号明显更小、且不带句末标点。
        if (bodyFontSize > 0 && fontSize < bodyFontSize * 0.92 &&
            text.Length <= 40 &&
            !text.EndsWith('.') &&
            mathSymbols >= 3)
        {
            return true;
        }

        return false;
    }
}
