namespace LightTranslate.Infrastructure.Translation;

public sealed record TranslationServiceOptions
{
    public const string DefaultBaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-v4-flash";

    public string ApiKey { get; init; } = string.Empty;

    public string BaseUrl { get; init; } = DefaultBaseUrl;

    public string Model { get; init; } = DefaultModel;

    public ThinkingMode ThinkingMode { get; init; } =
        ThinkingMode.Disabled;

    public ReasoningEffortLevel ReasoningEffort { get; init; } =
        ReasoningEffortLevel.ProviderDefault;

    public double Temperature { get; init; } = 0.2;
}
