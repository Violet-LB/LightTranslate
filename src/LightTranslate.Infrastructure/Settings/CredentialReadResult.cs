namespace LightTranslate.Infrastructure.Settings;

/// <summary>
/// 凭据文件的读取结果。
/// </summary>
public enum CredentialReadStatus
{
    /// <summary>凭据文件不存在，属于正常的首次使用。</summary>
    Missing,

    /// <summary>凭据已成功解密。</summary>
    Loaded,

    /// <summary>凭据存在但无法读取或解密（换机器、改过 Windows 密码、文件被占用）。</summary>
    Failed
}

/// <summary>
/// 凭据读取结果。必须区分「没有凭据」与「凭据读不出来」：把后者折叠成空值，
/// 会让下一次保存把唯一还能人工抢救的副本覆盖成一份空文档。
/// </summary>
public sealed record CredentialReadResult(
    string Payload,
    CredentialReadStatus Status)
{
    public static CredentialReadResult Missing { get; } =
        new(string.Empty, CredentialReadStatus.Missing);

    public static CredentialReadResult Failed { get; } =
        new(string.Empty, CredentialReadStatus.Failed);

    public static CredentialReadResult Loaded(string payload) =>
        new(payload ?? string.Empty, CredentialReadStatus.Loaded);

    public bool IsFailed => Status == CredentialReadStatus.Failed;
}
