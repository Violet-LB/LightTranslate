using System.Security.Cryptography;
using System.Text;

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

    public async Task<string> ReadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_credentialPath))
        {
            return string.Empty;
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
                return Encoding.UTF8.GetString(clearBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(clearBytes);
            }
        }
        catch (CryptographicException)
        {
            return string.Empty;
        }
        catch (IOException)
        {
            return string.Empty;
        }
    }

    public async Task WriteAsync(
        string apiKey,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(_credentialPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            if (File.Exists(_credentialPath))
            {
                File.Delete(_credentialPath);
            }

            return;
        }

        var clearBytes = Encoding.UTF8.GetBytes(apiKey.Trim());
        try
        {
            var protectedBytes = ProtectedData.Protect(
                clearBytes,
                Entropy,
                DataProtectionScope.CurrentUser);
            var temporaryPath = _credentialPath + ".tmp";
            await File.WriteAllBytesAsync(
                temporaryPath,
                protectedBytes,
                cancellationToken);
            File.Move(temporaryPath, _credentialPath, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clearBytes);
        }
    }
}
