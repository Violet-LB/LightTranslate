namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档翻译的状态变化。每块在开始与结束时各推一次，UI 据此更新列表与进度，
/// 不需要自己维护计数器。
/// </summary>
public sealed record DocumentStatusUpdate(
    DocumentBlock Block,
    DocumentBlockTranslation? Result,
    DocumentTranslationProgress Progress);

/// <summary>整篇翻译的结果。</summary>
public sealed record DocumentTranslationResult(
    bool Succeeded,
    DocumentLayout? Layout,
    string Message)
{
    public static DocumentTranslationResult Ok(DocumentLayout layout) =>
        new(true, layout, string.Empty);

    public static DocumentTranslationResult Failed(string message) =>
        new(false, null, message);
}

/// <summary>
/// 文档翻译编排端口：读取 → 抽取 → 判定可译块 → 逐块翻译 → 回写状态。
/// </summary>
public interface IDocumentTranslationService
{
    Task<DocumentTranslationResult> TranslateAsync(
        string path,
        IProgress<DocumentStatusUpdate>? progress,
        CancellationToken cancellationToken);

    /// <summary>重译单个块（用户在阅读器里点"重试此段"）。</summary>
    Task<DocumentBlockTranslation> RetranslateBlockAsync(
        DocumentBlock block,
        string documentTitle,
        CancellationToken cancellationToken);
}
