namespace LightTranslate.Core.Documents;

/// <summary>
/// 一篇已完成抽取的文档：页面几何 + 全部块。翻译与导出都只依赖它。
/// </summary>
public sealed record DocumentLayout
{
    public DocumentKind Kind { get; init; } = DocumentKind.Pdf;

    /// <summary>文档标题（PDF 元数据 / Markdown 首个一级标题 / 文件名）。</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>源文件绝对路径。</summary>
    public string SourcePath { get; init; } = string.Empty;

    /// <summary>源文件字节数。</summary>
    public long SourceLength { get; init; }

    public IReadOnlyList<DocumentPageInfo> Pages { get; init; } = [];

    public IReadOnlyList<DocumentBlock> Blocks { get; init; } = [];

    /// <summary>抽取阶段的非致命降级说明，例如"第 3 页无文本层，已用 OCR 兜底"。</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>全文档正文的众数字号。图注/表注判定与译文缩放都依赖它。</summary>
    public double BodyFontSize { get; init; }

    // 0 表示未标记的早期 PDF；仅对有相同原件的 PDF 提供可逆的重新解析。
    public const int PaperRevision = 3;
    public int LayoutRevision { get; init; }

    public int PageCount => Pages.Count;

    public IEnumerable<DocumentBlock> TranslatableBlocks =>
        Blocks.Where(block => block.IsTranslatable);

    public DocumentBlock? FindBlock(string id) =>
        Blocks.FirstOrDefault(block =>
            string.Equals(block.Id, id, StringComparison.Ordinal));

    /// <summary>用最新状态替换若干块，返回新的布局（布局本身不可变）。</summary>
    public DocumentLayout WithBlocks(IEnumerable<DocumentBlock> updated)
    {
        var map = updated.ToDictionary(
            block => block.Id,
            block => block,
            StringComparer.Ordinal);
        return this with
        {
            Blocks = Blocks
                .Select(block => map.TryGetValue(block.Id, out var found)
                    ? found
                    : block)
                .ToArray()
        };
    }

    public DocumentLayout WithPage(DocumentPageInfo page) =>
        this with
        {
            Pages = Pages
                .Select(existing => existing.PageNumber == page.PageNumber
                    ? page
                    : existing)
                .ToArray()
        };
}
