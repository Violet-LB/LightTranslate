namespace LightTranslate.Core.Documents;

/// <summary>
/// 导出编排：按格式选择对应的导出器。窗口只依赖它，不需要知道有几种导出实现。
/// </summary>
public interface IDocumentExportService
{
    /// <summary>当前可用的导出格式（顺序即导出对话框里的顺序，默认档在前）。</summary>
    IReadOnlyList<DocumentExportFormat> AvailableFormats { get; }

    Task<DocumentExportResult> ExportAsync(
        DocumentExportRequest request,
        CancellationToken cancellationToken);
}
