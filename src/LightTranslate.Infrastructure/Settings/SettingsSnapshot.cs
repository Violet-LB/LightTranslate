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
