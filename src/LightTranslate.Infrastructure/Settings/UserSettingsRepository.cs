using System.Text.Json;
using LightTranslate.Core.Input;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Settings;

public sealed class UserSettingsRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _settingsPath;
    private readonly IApiKeyStore _apiKeyStore;

    public UserSettingsRepository(
        string settingsPath,
        IApiKeyStore apiKeyStore)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        _settingsPath = settingsPath;
        _apiKeyStore = apiKeyStore ?? throw new ArgumentNullException(
            nameof(apiKeyStore));
    }

    public static UserSettingsRepository CreateDefault()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "LightTranslate");
        return new UserSettingsRepository(
            Path.Combine(directory, "settings.json"),
            new DpapiApiKeyStore(
                Path.Combine(directory, "credentials.dat")));
    }

    public async Task<SettingsSnapshot> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        var loadedSettings =
            await LoadSettingsDocumentAsync(cancellationToken);
        var settings = NormalizeSettings(loadedSettings);
        var credentialPayload =
            await _apiKeyStore.ReadAsync(cancellationToken);
        var apiKeys = DeserializeApiKeys(
            credentialPayload,
            settings.ActiveTranslationProfileId);
        return new SettingsSnapshot(settings, apiKeys);
    }

    public async Task SaveAsync(
        SettingsSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var settings = NormalizeSettings(snapshot.Settings);
        var json = JsonSerializer.Serialize(
            settings,
            SerializerOptions);
        var temporaryPath = _settingsPath + ".tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            json,
            cancellationToken);
        File.Move(temporaryPath, _settingsPath, overwrite: true);
        var profileIds = settings.TranslationProfiles
            .Select(profile => profile.Id)
            .ToHashSet(StringComparer.Ordinal);
        var apiKeys = snapshot.ApiKeys
            .Where(pair =>
                profileIds.Contains(pair.Key) &&
                !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Trim(),
                StringComparer.Ordinal);
        var credentialPayload = apiKeys.Count == 0
            ? string.Empty
            : JsonSerializer.Serialize(
                new ApiKeyDocument(2, apiKeys),
                SerializerOptions);
        await _apiKeyStore.WriteAsync(
            credentialPayload,
            cancellationToken);
    }

    private async Task<ApplicationSettings> LoadSettingsDocumentAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsPath))
        {
            return new ApplicationSettings();
        }

        try
        {
            var json = await File.ReadAllTextAsync(
                _settingsPath,
                cancellationToken);
            return JsonSerializer.Deserialize<ApplicationSettings>(
                       json,
                       SerializerOptions) ??
                   new ApplicationSettings();
        }
        catch (JsonException)
        {
            return new ApplicationSettings();
        }
        catch (IOException)
        {
            return new ApplicationSettings();
        }
    }

    private static ApplicationSettings NormalizeSettings(
        ApplicationSettings settings)
    {
        var profiles = new List<TranslationProfileSettings>();
        var usedIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var profile in settings.TranslationProfiles ?? [])
        {
            if (profile is null || profiles.Count >= 30)
            {
                continue;
            }

            var id = profile.Id?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(id) || !usedIds.Add(id))
            {
                continue;
            }

            profiles.Add(profile with
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(profile.Name)
                    ? profile.Model?.Trim() ??
                      TranslationServiceOptions.DefaultModel
                    : profile.Name.Trim(),
                BaseUrl = string.IsNullOrWhiteSpace(profile.BaseUrl)
                    ? TranslationServiceOptions.DefaultBaseUrl
                    : profile.BaseUrl.Trim(),
                Model = string.IsNullOrWhiteSpace(profile.Model)
                    ? TranslationServiceOptions.DefaultModel
                    : profile.Model.Trim(),
                ThinkingMode = Enum.IsDefined(profile.ThinkingMode)
                    ? profile.ThinkingMode
                    : ThinkingMode.ProviderDefault,
                ReasoningEffort =
                    Enum.IsDefined(profile.ReasoningEffort)
                        ? profile.ReasoningEffort
                        : ReasoningEffortLevel.ProviderDefault
            });
        }

        if (profiles.Count == 0)
        {
            profiles.Add(new TranslationProfileSettings
            {
                Id = TranslationProfileSettings.DefaultProfileId,
                Name = "默认模型",
                BaseUrl = settings.BaseUrl,
                Model = settings.Model,
                ThinkingMode = settings.UseDeepSeekNonThinking
                    ? ThinkingMode.Disabled
                    : ThinkingMode.ProviderDefault
            });
        }

        var activeId = profiles.Any(profile =>
            string.Equals(
                profile.Id,
                settings.ActiveTranslationProfileId,
                StringComparison.Ordinal))
            ? settings.ActiveTranslationProfileId
            : profiles[0].Id;
        var activeProfile = profiles.First(profile =>
            string.Equals(
                profile.Id,
                activeId,
                StringComparison.Ordinal));
        var ocrHotkey =
            HotkeyGestureParser.TryParse(
                settings.OcrHotkey,
                out var parsedHotkey)
                ? parsedHotkey!.DisplayText
                : ApplicationSettings.DefaultOcrHotkey;

        return settings with
        {
            ActiveTranslationProfileId = activeId,
            TranslationProfiles = profiles.ToArray(),
            BaseUrl = activeProfile.BaseUrl,
            Model = activeProfile.Model,
            UseDeepSeekNonThinking =
                activeProfile.ThinkingMode == ThinkingMode.Disabled,
            OcrHotkey = ocrHotkey
        };
    }

    private static IReadOnlyDictionary<string, string> DeserializeApiKeys(
        string payload,
        string legacyProfileId)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return new Dictionary<string, string>(
                StringComparer.Ordinal);
        }

        try
        {
            var document = JsonSerializer.Deserialize<ApiKeyDocument>(
                payload,
                SerializerOptions);
            if (document is { Version: 2, ApiKeys: not null })
            {
                return document.ApiKeys
                    .Where(pair =>
                        !string.IsNullOrWhiteSpace(pair.Key) &&
                        !string.IsNullOrWhiteSpace(pair.Value))
                    .ToDictionary(
                        pair => pair.Key,
                        pair => pair.Value.Trim(),
                        StringComparer.Ordinal);
            }
        }
        catch (JsonException)
        {
            // Version 1 stored one raw API key. Treat non-vault JSON as that
            // legacy value as well, so migration never discards credentials.
        }

        return new Dictionary<string, string>(
            StringComparer.Ordinal)
        {
            [legacyProfileId] = payload.Trim()
        };
    }

    private sealed record ApiKeyDocument(
        int Version,
        Dictionary<string, string> ApiKeys);
}
