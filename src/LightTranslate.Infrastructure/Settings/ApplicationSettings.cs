using LightTranslate.Infrastructure.Translation;
using LightTranslate.Core.Selection;

namespace LightTranslate.Infrastructure.Settings;

public sealed record ApplicationSettings
{
    public const string DefaultOcrHotkey = "F8";

    public string ActiveTranslationProfileId { get; init; } = string.Empty;

    public TranslationProfileSettings[] TranslationProfiles { get; init; } = [];

    // These fields are retained so settings created by older versions can be
    // migrated into the first translation profile.
    public string BaseUrl { get; init; } =
        TranslationServiceOptions.DefaultBaseUrl;

    public string Model { get; init; } =
        TranslationServiceOptions.DefaultModel;

    public bool UseDeepSeekNonThinking { get; init; } = true;

    public bool IsSelectionEnabled { get; init; } = true;

    public string[] DisabledApplications { get; init; } =
        SelectionAppPolicy.RecommendedDisabledApplications.ToArray();

    public string OcrHotkey { get; init; } = DefaultOcrHotkey;

    public bool FollowSystemTheme { get; init; } = true;

    public bool StartWithWindows { get; init; }

    public bool HasCompletedOnboarding { get; init; }
}
