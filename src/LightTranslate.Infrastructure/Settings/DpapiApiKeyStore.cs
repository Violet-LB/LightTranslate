using System.Security.Cryptography;
using System.Text;
using LightTranslate.Infrastructure.Storage;

namespace LightTranslate.Infrastructure.Settings;

public sealed class DpapiApiKeyStore : IApiKeyStore
{
    private static readonly byte[] Entropy =
        Encoding.UTF8.GetBytes("LightTranslate.ApiKey.v1");
    private readonly string _credentialPath;

    public DpapiApiKeyStore(string credentialPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialPath);
        _credentialPath = credentialPath;
    }

    public async Task<CredentialReadResult> ReadAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_credentialPath))
        {
            return CredentialReadResult.Missing;
        }

        try
        {
            var protectedBytes = await File.ReadAllBytesAsync(
                _credentialPath,
                cancellationToken);
            var clearBytes = ProtectedData.Unprotect(
                protectedBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            try
            {
                return CredentialReadResult.Loaded(
                    Encoding.UTF8.GetString(clearBytes));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clearBytes);
            }
        }
        catch (CryptographicException)
        {
            // 主密钥失效（换了机器或用户、改过 Windows 密码、从备份还原）与
            // 「用户没配 Key」必须区分开：折叠成空值会让下一次保存覆盖掉
            // 唯一还可能被人工抢救的密文。
            return CredentialReadResult.Failed;
        }
        catch (IOException)
        {
            return CredentialReadResult.Failed;
        }
        catch (UnauthorizedAccessException)
        {
            return CredentialReadResult.Failed;
        }
    }

    public async Task WriteAsync(
        string payload,
        CancellationToken cancellationToken)
    {
        // 空载荷也写成一份可解密的空文档，绝不删除文件。删除不可逆，
        // 而「没有任何 Key」用一份空文档就能表达。
        var clearBytes = Encoding.UTF8.GetBytes(payload ?? string.Empty);
        try
        {
            var protectedBytes = ProtectedData.Protect(
                clearBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            await StorageFile.WriteAllBytesAsync(
                _credentialPath,
                protectedBytes,
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
        }
    }
}
