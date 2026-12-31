using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public enum ReadingFilter
{
    Outline, All, Data, Figures, Limitations, Review, Notes, Untranslated, Flagged
}

public sealed record ReadingAnchor(
    string Id, int Index, int Page, string SectionId, string Section, bool IsHeading,
    bool HasData, bool IsFigure, bool IsLimitation)
{
    public string Reference(DocumentKind kind) => kind == DocumentKind.Pdf
        ? $"第 {Page} 页 · 段 {Index + 1}"
        : $"第 {Index + 1} 段";
}

public static class ReadingGuide
{
    private static readonly Regex Limitation = new(
        @"\b(limitations?|limited by|cannot|may not|does not imply|caution|threats to validity|failure cases?|future work|remains? unclear|generalizability|only evaluated)\b|局限|尚未|不能推断|仅适用|有待验证|外推",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static readonly Regex Evidence = new(
        @"[0-9](?:[0-9,.]*)(?:[%％]|\s*(?:ms|s|mm|cm|kg|hours?|days?|times|samples?|trials?|cases?|points?|patients?|subjects?|participants?)\b)|\b(?:p|n|r|auc|f1|accuracy|ci|score|mean|precision|recall)\s*[=:<>≤≥≈]?\s*\.?[0-9]|[0-9]\.[0-9]|[0-9]\s*[±×]|[0-9]\s*[人次例个项]",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    public static bool CanTranslate(DocumentBlock block) =>
        block.IsTranslatable && !DocumentBlockClassifier.IsSkipped(block.Kind) &&
        !string.IsNullOrWhiteSpace(block.Text);

    public static bool IsHeading(DocumentBlock block) =>
        block.Kind is DocumentBlockKind.Title or DocumentBlockKind.Heading or DocumentBlockKind.Abstract or DocumentBlockKind.Keywords;

    public static bool IsFigure(DocumentBlock block) =>
        block.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table or
            DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption or DocumentBlockKind.TableNote;

    public const string PageImageReason = "本页没有可用的文字块，可在原页上框选笔记。";

    // 纯扫描件或孤立图片页也需要页锚点，不应该因 OCR 失败而失去框选笔记能力。
    public static DocumentLayout EnsureReadablePages(DocumentLayout layout)
    {
        if (layout.Kind != DocumentKind.Pdf || layout.PageCount == 0) return layout;
        var indexed = layout.Blocks.ToLookup(b => b.PageNumber);
        var visible = VisibleBlocks(layout).Select(b => b.PageNumber).ToHashSet();
        if (layout.Pages.All(p => visible.Contains(p.PageNumber))) return layout;
        var blocks = new List<DocumentBlock>();
        foreach (var page in layout.Pages.OrderBy(p => p.PageNumber))
        {
            foreach (var block in indexed[page.PageNumber].OrderBy(b => b.ReadingOrder))
                blocks.Add(block with { ReadingOrder = blocks.Count });
            if (!visible.Contains(page.PageNumber))
                blocks.Add(new DocumentBlock
                {
                    Id = "page-only-" + page.PageNumber, PageNumber = page.PageNumber,
                    Kind = DocumentBlockKind.Figure, Rect = page.MediaBox, Text = "",
                    Status = DocumentBlockStatus.Skipped, SkipReason = PageImageReason,
                    ReadingOrder = blocks.Count
                });
        }
        return layout with { Blocks = blocks };
    }

    public static IReadOnlyList<DocumentBlock> VisibleBlocks(DocumentLayout layout)
    {
        // 图表内部的轴名、图例和单元格已经在原图中，保留其几何信息供 PDF 导出使用。
        var regions = layout.Blocks.Where(b => b.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table &&
            string.IsNullOrWhiteSpace(b.Text) && !b.Rect.IsEmpty).ToLookup(b => (b.PageNumber, b.Kind));
        return layout.Blocks.Where(block =>
        {
            if (DocumentDecorationPolicy.IsDecorationSkip(block)) return false;
            if (string.IsNullOrWhiteSpace(block.Text)) return IsFigure(block);
            if (layout.Kind == DocumentKind.Pdf && !block.Rect.IsEmpty &&
                block.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table &&
                regions[(block.PageNumber, block.Kind)].Any(area =>
                    area.Rect.Contains(block.Rect, 4) || (area.Rect.Area >= block.Rect.Area &&
                    area.Rect.OverlapRatio(block.Rect) > 0.88))) return false;
            return true;
        }).OrderBy(b => b.ReadingOrder).ToArray();
    }

    public static IReadOnlyList<ReadingAnchor> Index(IReadOnlyList<DocumentBlock> blocks)
    {
        var section = string.Empty;
        var sectionId = string.Empty;
        var result = new List<ReadingAnchor>(blocks.Count);
        var inLimitations = false;
        for (var index = 0; index < blocks.Count; index++)
        {
            var block = blocks[index];
            var heading = IsHeading(block);
            if (heading)
            {
                section = block.Kind is DocumentBlockKind.Abstract or DocumentBlockKind.Keywords ? Describe(block.Kind) :
                    DocumentSectionContextPolicy.NormalizeContextText(block.Text);
                sectionId = block.Id;
                inLimitations = Limitation.IsMatch(section);
            }
            var prose = CanTranslate(block);
            var data = block.Kind == DocumentBlockKind.Table ||
                (prose && !heading && Evidence.IsMatch(block.Text));
            result.Add(new(block.Id, index, block.PageNumber, sectionId, section, heading,
                data, IsFigure(block), prose && (inLimitations || Limitation.IsMatch(block.Text))));
        }
        return result;
    }

    public static string Describe(DocumentBlockKind kind) => kind switch
    {
        DocumentBlockKind.Title => "标题",
        DocumentBlockKind.Heading => "章节",
        DocumentBlockKind.Author => "作者",
        DocumentBlockKind.AuthorNote => "作者单位与说明",
        DocumentBlockKind.Abstract => "摘要",
        DocumentBlockKind.Keywords => "关键词",
        DocumentBlockKind.ListItem => "列表",
        DocumentBlockKind.FigureCaption => "图注",
        DocumentBlockKind.TableCaption => "表注",
        DocumentBlockKind.TableNote => "表格说明",
        DocumentBlockKind.Table => "表格",
        DocumentBlockKind.Figure => "插图",
        DocumentBlockKind.Code => "代码",
        DocumentBlockKind.Reference => "参考文献",
        DocumentBlockKind.Quote => "引用",
        DocumentBlockKind.Formula => "公式",
        _ => "正文"
    };

    public static string Snippet(string value, string query = "", int length = 72)
    {
        var text = value.ReplaceLineEndings(" ").Trim();
        if (text.Length <= length) return text;
        var match = query.Length == 0 ? 0 : text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
        var start = Math.Clamp(match - 14, 0, Math.Max(0, text.Length - length));
        if (start > 0 && char.IsLowSurrogate(text[start])) start--;
        var end = Math.Min(start + length, text.Length);
        if (end < text.Length && char.IsLowSurrogate(text[end])) end--;
        return (start > 0 ? "…" : "") + text[start..end] + (end < text.Length ? "…" : "");
    }

    public static bool Matches(ReadingFilter filter, DocumentBlock block,
        ReadingAnchor anchor, TranslationReview review, ReadingNote? note, bool flagged = false) => filter switch
    {
        ReadingFilter.Outline => anchor.IsHeading,
        ReadingFilter.Data => anchor.HasData,
        ReadingFilter.Figures => anchor.IsFigure,
        ReadingFilter.Limitations => anchor.IsLimitation,
        ReadingFilter.Review => review.HasDifferences || block.Status == DocumentBlockStatus.Failed,
        ReadingFilter.Notes => note is not null,
        ReadingFilter.Flagged => flagged,
        ReadingFilter.Untranslated => CanTranslate(block) && block.Status != DocumentBlockStatus.Done,
        _ => true
    };

    public static string? FindText(DocumentBlock block, ReadingNote? note, string query)
    {
        foreach (var text in new[] { block.Text, block.Translation, note?.Comment, note?.Category, note?.Markup?.SearchText })
        {
            if (!string.IsNullOrWhiteSpace(text) &&
                text.Contains(query, StringComparison.OrdinalIgnoreCase)) return text;
        }
        return null;
    }
}
