using LightTranslate.Core.Documents;
using LightTranslate.Core.Ocr;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// 按文件类型分派 <see cref="IDocumentReader"/>，并持有页面渲染器。
/// 组合根（App.xaml.cs）用 <see cref="CreateDefault"/> 造一份，UI 只依赖它。
/// </summary>
public sealed class DocumentReaderRegistry
{
    private readonly IReadOnlyList<IDocumentReader> _readers;

    /// <summary>构造注册表。</summary>
    /// <param name="readers">读取器列表；为 null 时只用 PDF 与 Markdown 两个内置实现。</param>
    /// <param name="pageRenderer">页面渲染器；为 null 时用 <see cref="PdfPageRenderer"/>。</param>
    public DocumentReaderRegistry(
        IEnumerable<IDocumentReader>? readers = null,
        IDocumentPageRenderer? pageRenderer = null)
    {
        _readers = readers?.ToArray() ??
        [
            new PdfDocumentReader(),
            new MarkdownDocumentReader()
        ];
        PageRenderer = pageRenderer ?? new PdfPageRenderer();
    }

    /// <summary>全部读取器，按注册顺序。</summary>
    public IReadOnlyList<IDocumentReader> Readers => _readers;

    /// <summary>页面位图渲染器（Markdown 没有页面位图，渲染返回 null）。</summary>
    public IDocumentPageRenderer PageRenderer { get; }

    /// <summary>内置实现：PDF（含 OCR 兜底）+ Markdown。</summary>
    /// <param name="ocrService">PDF 扫描页兜底用的 OCR 服务，可为 null。</param>
    public static DocumentReaderRegistry CreateDefault(IOcrService? ocrService = null) =>
        new(
            [
                new PdfDocumentReader(ocrService),
                new MarkdownDocumentReader()
            ],
            new PdfPageRenderer());

    /// <summary>该扩展名是否有读取器能处理。</summary>
    public bool CanRead(string path) => Find(path) is not null;

    /// <summary>找出能处理该路径的读取器；没有时返回 null。</summary>
    public IDocumentReader? Find(string path) =>
        string.IsNullOrWhiteSpace(path)
            ? null
            : _readers.FirstOrDefault(reader => reader.CanRead(path));

    /// <summary>
    /// 读取一篇文档。没有匹配的读取器时返回中文失败说明，不抛异常。
    /// </summary>
    public Task<DocumentSource> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var reader = Find(path);
        return reader is null
            ? Task.FromResult(DocumentSource.Failed(
                "暂不支持这种文件类型，目前只能打开 PDF 与 Markdown（.md）。"))
            : reader.ReadAsync(path, cancellationToken);
    }
}
