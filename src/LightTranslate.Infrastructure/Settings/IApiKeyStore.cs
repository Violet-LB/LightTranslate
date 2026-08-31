namespace LightTranslate.Infrastructure.Settings;

public interface IApiKeyStore
{
    Task<string> ReadAsync(CancellationToken cancellationToken);

    Task WriteAsync(string apiKey, CancellationToken cancellationToken);
}
