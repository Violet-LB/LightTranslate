using LightTranslate.Core.Documents;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// 导出编排：按格式分派到具体导出器。窗口只依赖 <see cref="IDocumentExportService"/>，
/// 因此新增导出格式不需要动界面。
/// </summary>
public sealed class DocumentExportService : IDocumentExportService
{
    private readonly IReadOnlyDictionary<DocumentExportFormat, IDocumentExporter>
        _exporters;

    public DocumentExportService(
        IEnumerable<IDocumentExporter> exporters,
        bool preferPdfFirst = true)
    {
        ArgumentNullException.ThrowIfNull(exporters);
        var list = exporters.ToArray();
        foreach (var exporter in list)
        {
            ArgumentNullException.ThrowIfNull(exporter);
        }

        _exporters = list.ToDictionary(
            exporter => exporter.Format,
            exporter => exporter);

        // 导出对话框的默认档必须是 PDF（产品需求），所以 PDF 排在最前。
        var formats = _exporters.Keys.ToList();
        if (preferPdfFirst)
        {
            formats = formats
                .OrderBy(format => format == DocumentExportPolicy.DefaultFormat
                    ? 0
                    : 1)
                .ToList();
        }

        AvailableFormats = formats;
    }

    public IReadOnlyList<DocumentExportFormat> AvailableFormats { get; }

    public async Task<DocumentExportResult> ExportAsync(
        DocumentExportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_exporters.TryGetValue(request.Format, out var exporter))
        {
            return DocumentExportResult.Failed(
                $"{DocumentExportPolicy.Describe(request.Format)} 导出在当前版本不可用。");
        }

        if (!exporter.CanExport(request.Layout))
        {
            return DocumentExportResult.Failed(
                $"{DocumentExportPolicy.Describe(request.Format)} 导出不支持这篇文档，"
                + "请改用另一种格式。");
        }

        var targetDirectory = Path.GetDirectoryName(request.TargetPath);
        if (!string.IsNullOrEmpty(targetDirectory) &&
            !Directory.Exists(targetDirectory))
        {
            return DocumentExportResult.Failed("目标文件夹不存在，请重新选择保存位置。");
        }

        if (File.Exists(request.TargetPath))
        {
            // 不静默覆盖：用户可能把导出路径选成了原文件。
            return DocumentExportResult.Failed(
                "目标文件已存在，请换一个文件名或先删除它。");
        }

        try
        {
            return await exporter
                .ExportAsync(request, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return DocumentExportResult.Failed("导出已取消。");
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // 原生 IO 文案是英文且带绝对路径，不能直接展示给用户。
            return DocumentExportResult.Failed(
                "无法写入文件，请检查目标位置是否可写或磁盘是否已满。");
        }
    }

    /// <summary>导出前的可用性检查，供窗口在按钮上做禁用提示。</summary>
    public static bool IsUsableTarget(
        DocumentLayout layout,
        DocumentExportFormat format,
        string targetPath) =>
        !string.IsNullOrWhiteSpace(targetPath) &&
        Path.GetExtension(targetPath).Length > 0 &&
        DocumentExportPolicy.FormatFromPath(targetPath) == format;
}
