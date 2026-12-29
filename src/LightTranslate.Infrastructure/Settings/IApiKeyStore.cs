namespace LightTranslate.Infrastructure.Settings;

public interface IApiKeyStore
{
    Task<CredentialReadResult> ReadAsync(CancellationToken cancellationToken);

    /// <summary>
    /// 写入凭据载荷。空载荷写成一份可解密的空文档，而不是删除文件。
    /// </summary>
    Task WriteAsync(string payload, CancellationToken cancellationToken);
}
