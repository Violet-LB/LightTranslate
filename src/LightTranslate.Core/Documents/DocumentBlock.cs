using System.Security.Cryptography;
using System.Text;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档中的一个内容块。坐标一律使用 PDF 点（1/72 英寸）、原点在页面左上角。
/// </summary>
public sealed record DocumentBlock
{
    /// <summary>页内稳定标识：<c>p{页码}-b{序号}</c>。跨重排保持不变，用于进度与缓存。</summary>
    public required string Id { get; init; }

    /// <summary>页码，从 1 开始。</summary>
    public required int PageNumber { get; init; }

    /// <summary>块在页面上的外接矩形。</summary>
    public required ScreenRect Rect { get; init; }

    public required DocumentBlockKind Kind { get; init; }

    /// <summary>原文文本。段落内的硬换行已合并，行内公式已就地替换为占位符。</summary>
    public required string Text { get; init; }
    public LightTranslate.Core.Translation.TranslationDirection Direction { get; init; }

    public DocumentBlockStyle Style { get; init; } = DocumentBlockStyle.Empty;

    /// <summary>阅读顺序序号，从 0 开始，全文档连续。</summary>
    public int ReadingOrder { get; init; }

    /// <summary>
    /// 块内的定位片段：行内公式与不可翻译片段按原样重绘，其余部分由译文替换。
    /// 为空表示整块都是普通文字。
    /// </summary>
    public IReadOnlyList<DocumentTextSpan> Spans { get; init; } = [];

    /// <summary>
    /// 原文指纹（文本 + 块类型 + 排序位置）。翻译缓存的键，与 <see cref="Id"/> 不同：
    /// 同 Id 的块内容变化会得到不同的指纹。
    /// </summary>
    public string SourceHash { get; init; } = string.Empty;

    /// <summary>中文译文；null 表示尚未翻译。</summary>
    public string? Translation { get; init; }

    public DocumentBlockStatus Status { get; init; } = DocumentBlockStatus.Pending;

    /// <summary>不翻译的原因，只在 <see cref="Status"/> 为 Skipped 时有值。</summary>
    public string SkipReason { get; init; } = string.Empty;

    /// <summary>翻译失败的用户可见说明；只在 Failed 时有值。</summary>
    public string FailureMessage { get; init; } = string.Empty;

    public bool IsTranslatable => Status is not DocumentBlockStatus.Skipped;

    /// <summary>
    /// 计算原文指纹。调用方在构造块时使用，保证缓存键在全仓库只有一处实现。
    /// </summary>
    public static string ComputeSourceHash(
        string text,
        DocumentBlockKind kind,
        int readingOrder) =>
        Convert.ToHexString(
            SHA256.HashData(
                Encoding.UTF8.GetBytes(
                    $"{(int)kind}|{readingOrder}|{text}")))
            .ToLowerInvariant();
}
