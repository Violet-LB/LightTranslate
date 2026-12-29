using LightTranslate.Core.Documents;
using LightTranslate.Core.Ocr;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// PDF 文档读取端口实现：PdfPig 抽取版面，无文本层的页面用 OCR 兜底。
/// 所有失败都以中文说明返回，不向 UI 抛异常。
/// </summary>
public sealed class PdfDocumentReader : IDocumentReader
{
    private readonly IOcrService? _ocrService;

    /// <summary>构造读取器。</summary>
    /// <param name="ocrService">
    /// OCR 兜底服务；为 null 时扫描页只记警告并保留原图。
    /// </param>
    public PdfDocumentReader(IOcrService? ocrService = null)
    {
        _ocrService = ocrService;
    }

    /// <inheritdoc />
    public DocumentKind Kind => DocumentKind.Pdf;

    /// <summary>扩展名是 .pdf 时由本读取器处理。</summary>
    public bool CanRead(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        string.Equals(
            Path.GetExtension(path),
            ".pdf",
            StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 读取一篇 PDF。抽取是 CPU 密集的同步过程，这里放到线程池，避免阻塞 UI 线程。
    /// </summary>
    public Task<DocumentSource> ReadAsync(
        string path,
        CancellationToken cancellationToken) =>
        Task.Run(
            () => PdfLayoutExtractor.ExtractAsync(
                path,
                _ocrService,
                cancellationToken),
            cancellationToken);
}
