namespace LightTranslate.Infrastructure.Storage;

/// <summary>
/// 持久化文件的加载结果。
/// </summary>
public enum StorageLoadStatus
{
    /// <summary>文件不存在，按首次使用处理。</summary>
    Missing,

    /// <summary>文件已成功读取。</summary>
    Loaded,

    /// <summary>读取或解析失败；原文件已备份保留，可以安全写入。</summary>
    Recovered,

    /// <summary>读取或解析失败且无法备份原文件；写入会销毁唯一副本，必须拒绝。</summary>
    Unreadable
}
