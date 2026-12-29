using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Translation;

public sealed class ApiEndpointBuilderTests
{
    [Theory]
    [InlineData("https://api.deepseek.com", "https://api.deepseek.com/chat/completions")]
    [InlineData("https://example.com/", "https://example.com/chat/completions")]
    [InlineData("https://example.com/v1", "https://example.com/v1/chat/completions")]
    [InlineData("https://example.com/v1/", "https://example.com/v1/chat/completions")]
    [InlineData("https://example.com/chat/completions", "https://example.com/chat/completions")]
    [InlineData("http://localhost:8080/v1", "http://localhost:8080/v1/chat/completions")]
    [InlineData("http://127.0.0.1:8080", "http://127.0.0.1:8080/chat/completions")]
    public void Build_CombinesBaseUrlAndEndpointWithoutLosingBasePath(
        string baseUrl,
        string expected)
    {
        Assert.Equal(expected, ApiEndpointBuilder.Build(baseUrl).AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("ftp://example.com")]
    [InlineData("http://example.com")]
    public void Build_RejectsInvalidBaseUrl(string baseUrl)
    {
        Assert.ThrowsAny<ArgumentException>(() => ApiEndpointBuilder.Build(baseUrl));
    }
}
