namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档读取端口。实现必须对"打不开/扫描件/加密"给出中文说明，而不是抛异常。
/// </summary>
public interface IDocumentReader
{
    DocumentKind Kind { get; }

    /// <summary>该实现是否能处理这个扩展名。</summary>
    bool CanRead(string path);

    Task<DocumentSource> ReadAsync(
        string path,
        CancellationToken cancellationToken);
}
