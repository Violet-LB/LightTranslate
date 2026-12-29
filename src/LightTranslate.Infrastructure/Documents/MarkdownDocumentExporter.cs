using System.Text;
using LightTranslate.Core.Documents;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// 导出公共动作：目标已存在时不静默覆盖，写盘一律"临时文件 + 改名"，
/// 让失败不会留下半截文件。
/// </summary>
internal static class DocumentExportFile
{
    /// <summary>
    /// 公共写盘动作：目标已存在时不静默覆盖，写盘一律"临时文件 + 改名"，
    /// 失败不会留下半截文件。
    /// </summary>
    /// <param name="successMessage">改名成功后才求值的说明文字（写盘期间才知道的降级信息）。</param>
    public static async Task<DocumentExportResult> WriteAsync(
        string targetPath,
        Func<string, CancellationToken, Task> writer,
        CancellationToken cancellationToken,
        Func<string>? successMessage = null)
    {
        ArgumentNullException.ThrowIfNull(targetPath);
        ArgumentNullException.ThrowIfNull(writer);
        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return DocumentExportResult.Failed("没有指定导出路径。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(targetPath);
        }
        catch (Exception exception) when (exception is ArgumentException or
            NotSupportedException or PathTooLongException)
        {
            return DocumentExportResult.Failed($"导出路径无效：{exception.Message}");
        }

        if (File.Exists(fullPath))
        {
            return DocumentExportResult.Failed(
                $"目标文件已存在，未覆盖：{fullPath}。请换一个文件名或先删除它。");
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
        {
            return DocumentExportResult.Failed($"目标目录不存在：{directory}。");
        }

        var temporary = fullPath + ".tmp";
        try
        {
            await writer(temporary, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, fullPath, overwrite: false);
            return new DocumentExportResult(
                true,
                fullPath,
                successMessage?.Invoke() ?? string.Empty);
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException or NotSupportedException or
            InvalidDataException or InvalidOperationException)
        {
            TryDelete(temporary);
            return DocumentExportResult.Failed($"写入文件失败：{exception.Message}");
        }
    }

    /// <summary>把已经写好的临时文件改名到目标；目标存在则不覆盖。</summary>
    public static DocumentExportResult MoveIntoPlace(
        string temporaryPath,
        string targetPath)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(targetPath);
        }
        catch (Exception exception) when (exception is ArgumentException or
            NotSupportedException or PathTooLongException)
        {
            return DocumentExportResult.Failed($"导出路径无效：{exception.Message}");
        }

        if (File.Exists(fullPath))
        {
            return DocumentExportResult.Failed(
                $"目标文件已存在，未覆盖：{fullPath}。");
        }

        File.Move(temporaryPath, fullPath, overwrite: false);
        return DocumentExportResult.Ok(fullPath);
    }

    /// <summary>UTF-8 无 BOM 写文本（Markdown 导出用）。</summary>
    public static async Task WriteTextAsync(
        string path,
        string text,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            1 << 16,
            useAsync: true);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
            .GetBytes(text);
        await stream.WriteAsync(bytes, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 清理失败不改变导出结论。
        }
        catch (UnauthorizedAccessException)
        {
            // 同上。
        }
    }
}

/// <summary>
/// Markdown 导出：直接用 Core 的 <see cref="MarkdownDocumentWriter"/> 序列化，
/// 不做二次排版（表格、代码、公式、图片语法逐字保留，只追加译文）。
/// </summary>
public sealed class MarkdownDocumentExporter : IDocumentExporter
{
    public DocumentExportFormat Format => DocumentExportFormat.Markdown;

    public bool CanExport(DocumentLayout layout) =>
        layout is not null && (layout.Blocks.Count > 0 || layout.Pages.Count > 0);

    public Task<DocumentExportResult> ExportAsync(
        DocumentExportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format != DocumentExportFormat.Markdown)
        {
            return Task.FromResult(DocumentExportResult.Failed(
                "Markdown 导出器只处理 .md 目标。"));
        }

        if (!CanExport(request.Layout))
        {
            return Task.FromResult(DocumentExportResult.Failed(
                "这篇文档没有可导出的内容。"));
        }

        var markdown = MarkdownDocumentWriter.Write(
            request.Layout,
            request.Content);
        return DocumentExportFile.WriteAsync(
            request.TargetPath,
            (path, token) => DocumentExportFile.WriteTextAsync(
                path,
                markdown,
                token),
            cancellationToken);
    }
}
