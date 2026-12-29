namespace LightTranslate.Infrastructure.Translation;

public static class ApiEndpointBuilder
{
    public const string DefaultEndpoint = "chat/completions";

    public static Uri Build(string baseUrl, string endpoint = DefaultEndpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);

        var normalizedBase = baseUrl.Trim().TrimEnd('/');
        var normalizedEndpoint = endpoint.Trim().Trim('/');

        if (!Uri.TryCreate(normalizedBase, UriKind.Absolute, out var baseUri))
        {
            throw new ArgumentException("Base URL 必须是绝对地址。", nameof(baseUrl));
        }

        if (baseUri.Scheme is not ("https" or "http"))
        {
            throw new ArgumentException("Base URL 只支持 HTTP 或 HTTPS。", nameof(baseUrl));
        }

        if (baseUri.Scheme == Uri.UriSchemeHttp &&
            !baseUri.IsLoopback)
        {
            throw new ArgumentException(
                "在线翻译地址必须使用 HTTPS；仅本机测试地址允许 HTTP。",
                nameof(baseUrl));
        }

        var suffix = baseUri.AbsolutePath.TrimEnd('/');
        if (suffix.EndsWith($"/{normalizedEndpoint}", StringComparison.OrdinalIgnoreCase))
        {
            return baseUri;
        }

        return new Uri($"{normalizedBase}/{normalizedEndpoint}", UriKind.Absolute);
    }
}
