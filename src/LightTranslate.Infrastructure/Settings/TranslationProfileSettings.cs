using System.Text.Json.Serialization;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Settings;

public sealed record TranslationProfileSettings
{
    public const string DefaultProfileId = "default";

    public string Id { get; init; } = DefaultProfileId;

    public string Name { get; init; } = "DeepSeek 默认";

    public string BaseUrl { get; init; } =
        TranslationServiceOptions.DefaultBaseUrl;

    public string Model { get; init; } =
        TranslationServiceOptions.DefaultModel;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ThinkingMode ThinkingMode { get; init; } =
        ThinkingMode.Disabled;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ReasoningEffortLevel ReasoningEffort { get; init; } =
        ReasoningEffortLevel.ProviderDefault;
}
