using System.Text;
using LightTranslate.Core.Documents;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// Markdown 文档读取端口实现：只负责文件 IO 与编码，解析全部交给 Core 的
/// <see cref="MarkdownDocumentParser"/>（纯函数，可单测）。
/// </summary>
public sealed class MarkdownDocumentReader : IDocumentReader
{
    /// <summary>文件大小上限：Markdown 是纯文本，8 MB 已经远超正常文档。</summary>
    public const long MaxFileBytes = 8L * 1024 * 1024;

    /// <inheritdoc />
    public DocumentKind Kind => DocumentKind.Markdown;

    /// <summary>扩展名是 .md / .markdown 时由本读取器处理。</summary>
    public bool CanRead(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var extension = Path.GetExtension(path);
        return string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".markdown", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 读取一篇 Markdown。文件不存在、过大、编码失败都返回中文失败说明。
    /// </summary>
    public async Task<DocumentSource> ReadAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DocumentSource.Failed("没有指定文件路径。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or
            PathTooLongException)
        {
            return DocumentSource.Failed($"文件路径无效：{exception.Message}");
        }

        FileInfo info;
        try
        {
            info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                return DocumentSource.Failed("文件不存在或已被移动。");
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return DocumentSource.Failed($"无法读取文件信息：{exception.Message}");
        }

        if (info.Length == 0)
        {
            return DocumentSource.Failed("文件是空的。");
        }

        if (info.Length > MaxFileBytes)
        {
            return DocumentSource.Failed(
                $"Markdown 文件 {info.Length / (1024 * 1024)} MB，" +
                $"超过 {MaxFileBytes / (1024 * 1024)} MB 上限。");
        }

        string text;
        try
        {
            using var reader = new StreamReader(
                fullPath,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            DecoderFallbackException)
        {
            return DocumentSource.Failed($"Markdown 文件读取失败：{exception.Message}");
        }

        if (text.Trim().Length == 0)
        {
            return DocumentSource.Failed("Markdown 文件里没有可读内容。");
        }

        return DocumentSource.Ok(
            MarkdownDocumentParser.Parse(text, fullPath, info.Length));
    }
}
