using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Settings;

public sealed record SettingsSnapshot(
    ApplicationSettings Settings,
    IReadOnlyDictionary<string, string> ApiKeys)
{
    public TranslationProfileSettings ActiveTranslationProfile =>
        Settings.TranslationProfiles.FirstOrDefault(
            profile => string.Equals(
                profile.Id,
                Settings.ActiveTranslationProfileId,
                StringComparison.Ordinal)) ??
        Settings.TranslationProfiles.FirstOrDefault() ??
        new TranslationProfileSettings();

    public string ApiKey => GetApiKey(ActiveTranslationProfile.Id);

    public TranslationProfileSettings LatexTranslationProfile =>
        Settings.TranslationProfiles.FirstOrDefault(profile =>
            string.Equals(profile.Id, Settings.LatexTranslationProfileId,
                StringComparison.Ordinal)) ?? ActiveTranslationProfile;

    public TranslationServiceOptions CreateTranslationOptions(bool forLatex = false, bool forReview = false)
    {
        var profile = forLatex ? LatexTranslationProfile : forReview ?
            Settings.TranslationProfiles.FirstOrDefault(p => p.Id == Settings.ReviewProfileId) ??
                ActiveTranslationProfile : ActiveTranslationProfile;
        return new TranslationServiceOptions
        {
            ApiKey = GetApiKey(profile.Id),
            BaseUrl = profile.BaseUrl,
            Model = profile.Model,
            Domain = Settings.TranslationDomain,
            ProtectInlineContent = true,
            ThinkingMode = profile.ThinkingMode,
            ReasoningEffort = profile.ReasoningEffort
        };
    }

    public string GetApiKey(string profileId) =>
        ApiKeys.TryGetValue(profileId, out var apiKey)
            ? apiKey
            : string.Empty;

    public static SettingsSnapshot CreateDefault() =>
        new(
            new ApplicationSettings
            {
                ActiveTranslationProfileId =
                    TranslationProfileSettings.DefaultProfileId,
                TranslationProfiles =
                [
                    new TranslationProfileSettings()
                ]
            },
            new Dictionary<string, string>(
                StringComparer.Ordinal));
}
