using System.Text;

namespace LightTranslate.Infrastructure.Storage;

/// <summary>
/// 持久化文件的共享读写原语。
/// </summary>
internal static class StorageFile
{
    internal static Task WriteAllTextAsync(
        string path,
        string contents,
        CancellationToken cancellationToken) =>
        WriteAllBytesAsync(
            path,
            Encoding.UTF8.GetBytes(contents),
            cancellationToken);

    /// <summary>
    /// 写临时文件、刷到物理磁盘、再改名。缺少刷盘时掉电可能留下截断的正式文件，
    /// 而截断文件会被读取端当成损坏，进而触发放大破坏的回退路径。
    /// </summary>
    internal static async Task WriteAllBytesAsync(
        string path,
        byte[] contents,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = path + ".tmp";
        var stream = new FileStream(
            temporaryPath,
            FileMode.Create,
            FileAccess.Write,
            FileShare.None,
            bufferSize: 4096,
            FileOptions.Asynchronous | FileOptions.WriteThrough);
        await using (stream)
        {
            await stream.WriteAsync(contents, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporaryPath, path, overwrite: true);
    }

    /// <summary>
    /// 把无法解析的原文件改名保留，使后续保存不会销毁唯一的副本。
    /// 返回 false 表示原文件存在但无法保留，调用方必须放弃写入。
    /// </summary>
    internal static bool TryPreserveUnreadable(
        string path,
        out string? backupPath)
    {
        backupPath = null;
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            var candidate = $"{path}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmssfff}";
            File.Move(path, candidate);
            backupPath = candidate;
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
