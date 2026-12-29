namespace LightTranslate.Infrastructure.Storage;

/// <summary>
/// 原文件无法读取、也无法改名备份，因此拒绝写入：继续写会销毁唯一的副本。
/// 与普通 IO 失败分开，好让界面能说明真正的原因。
/// </summary>
public sealed class StorageWriteRefusedException : IOException
{
    public StorageWriteRefusedException(string message)
        : base(message)
    {
    }
}
