using System.Text.Json;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Input;
using LightTranslate.Infrastructure.Storage;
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

    /// <summary>
    /// 最近一次加载的结果。Recovered 表示文件内容无法解析、已改名备份保留；
    /// Unreadable 表示文件当前读不出来，此时必须拒绝写入。
    /// </summary>
    public StorageLoadStatus LoadStatus { get; private set; } =
        StorageLoadStatus.Missing;

    /// <summary>最近一次读取凭据的结果。</summary>
    public CredentialReadStatus CredentialStatus { get; private set; } =
        CredentialReadStatus.Missing;

    /// <summary>读取失败时原文件的备份路径；未产生备份时为 null。</summary>
    public string? LastBackupPath { get; private set; }

    /// <summary>凭据存在但读不出来（换机器、改过 Windows 密码、文件被占用）。</summary>
    public bool HasUnreadableCredential =>
        CredentialStatus == CredentialReadStatus.Failed;

    /// <summary>设置文件曾无法解析，当前使用的是重建后的默认值。</summary>
    public bool RecoveredFromUnreadableFile =>
        LoadStatus == StorageLoadStatus.Recovered;

    /// <summary>设置文件当前读不出来，本会话内拒绝一切写入。</summary>
    public bool IsWriteRefused =>
        LoadStatus == StorageLoadStatus.Unreadable;

    private IReadOnlyDictionary<string, string> _loadedApiKeys =
        new Dictionary<string, string>(StringComparer.Ordinal);

    public async Task<SettingsSnapshot> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        var loadedDocument =
            await LoadSettingsDocumentAsync(cancellationToken);
        LoadStatus = loadedDocument.Status;
        LastBackupPath = loadedDocument.BackupPath;

        var settings = NormalizeSettings(loadedDocument.Settings);
        var credentials = await _apiKeyStore.ReadAsync(cancellationToken);
        CredentialStatus = credentials.Status;
        var apiKeys = DeserializeApiKeys(
            credentials.Payload,
            settings.ActiveTranslationProfileId);
        _loadedApiKeys = apiKeys;
        return new SettingsSnapshot(settings, apiKeys);
    }

    public async Task SaveAsync(
        SettingsSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (LoadStatus == StorageLoadStatus.Unreadable)
        {
            throw new StorageWriteRefusedException(
                "设置文件当前无法读取，本次改动没有保存，以免覆盖原有数据。");
        }

        var settings = NormalizeSettings(snapshot.Settings);
        var json = JsonSerializer.Serialize(
            settings,
            SerializerOptions);
        await StorageFile.WriteAllTextAsync(
            _settingsPath,
            json,
            cancellationToken);

        // Store every key the caller hands over; never decide here that one is
        // an orphan. The settings window builds this dictionary from the
        // profiles it currently holds, so deleting a profile already removes
        // its key.
        var apiKeys = snapshot.ApiKeys
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Trim(),
                StringComparer.Ordinal);

        // A recovered load rebuilds the profile list from defaults, so the
        // caller cannot know about keys whose profile metadata was lost - the
        // settings window in particular builds its dictionary from that
        // rebuilt list. Merge back what was read at load time, letting the
        // caller win on the same id, or saving once would rewrite
        // credentials.dat without those keys and there is no credential
        // backup to recover them from.
        if (LoadStatus == StorageLoadStatus.Recovered)
        {
            foreach (var pair in _loadedApiKeys)
            {
                apiKeys.TryAdd(pair.Key, pair.Value);
            }
        }

        // Writing an empty payload over a credential file that exists but
        // cannot be decrypted would destroy the only copy that might still be
        // recoverable. Keep it until the user supplies a key again.
        if (apiKeys.Count == 0 && HasUnreadableCredential)
        {
            return;
        }

        var credentialPayload = apiKeys.Count == 0
            ? string.Empty
            : JsonSerializer.Serialize(
                new ApiKeyDocument(2, apiKeys),
                SerializerOptions);
        await _apiKeyStore.WriteAsync(
            credentialPayload,
            cancellationToken);

        LoadStatus = StorageLoadStatus.Loaded;

        // The file on disk is now decryptable and holds what the caller gave
        // us. Leaving this stuck on Failed would keep the "cannot decrypt"
        // banner up and, worse, make the guard above swallow every later
        // attempt to clear the keys.
        CredentialStatus = CredentialReadStatus.Loaded;
    }

    private sealed record SettingsDocumentLoad(
        ApplicationSettings Settings,
        StorageLoadStatus Status,
        string? BackupPath);

    private async Task<SettingsDocumentLoad> LoadSettingsDocumentAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_settingsPath))
        {
            return new SettingsDocumentLoad(
                new ApplicationSettings(),
                StorageLoadStatus.Missing,
                null);
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(
                _settingsPath,
                cancellationToken);
        }
        catch (IOException)
        {
            // The file may be perfectly good and merely locked right now, so
            // refuse to write instead of moving it aside.
            return RefuseWrites();
        }
        catch (UnauthorizedAccessException)
        {
            return RefuseWrites();
        }

        try
        {
            var settings = JsonSerializer.Deserialize<ApplicationSettings>(
                               json,
                               SerializerOptions) ??
                           new ApplicationSettings();
            return new SettingsDocumentLoad(
                settings,
                StorageLoadStatus.Loaded,
                null);
        }
        catch (JsonException)
        {
            // The content itself is unusable, so moving it aside cannot lose a
            // usable configuration.
            return PreserveUnreadableContent();
        }
    }

    private static SettingsDocumentLoad RefuseWrites() =>
        new(
            new ApplicationSettings(),
            StorageLoadStatus.Unreadable,
            null);

    private SettingsDocumentLoad PreserveUnreadableContent()
    {
        var preserved = StorageFile.TryPreserveUnreadable(
            _settingsPath,
            out var backupPath);
        return new SettingsDocumentLoad(
            new ApplicationSettings(),
            preserved
                ? StorageLoadStatus.Recovered
                : StorageLoadStatus.Unreadable,
            backupPath);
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
        var englishHotkey =
            HotkeyGestureParser.TryParse(
                settings.ChineseToEnglishHotkey,
                out var parsedEnglishHotkey)
                ? parsedEnglishHotkey!.DisplayText
                : ApplicationSettings.DefaultChineseToEnglishHotkey;
        if (englishHotkey == ocrHotkey)
        {
            // 旧设置可能已用 F9 做 OCR；升级不能抢走原有快捷键。
            englishHotkey = ocrHotkey == ApplicationSettings.DefaultChineseToEnglishHotkey
                ? "F10" : ApplicationSettings.DefaultChineseToEnglishHotkey;
        }

        var quick = HotkeyGestureParser.TryParseDocumentHotkey(settings.SelectionHotkey, out var selected)
            ? HotkeyGestureParser.Format(selected!) : ApplicationSettings.DefaultSelectionHotkey;
        if (HotkeyGestureParser.Normalize(quick) == HotkeyGestureParser.Normalize(settings.DocumentHotkey))
            quick = quick == ApplicationSettings.DefaultSelectionHotkey ? "Ctrl+Alt+W" : ApplicationSettings.DefaultSelectionHotkey;
        return settings with
        {
            SelectionHotkey = quick,
            SelectionPresentation = Enum.IsDefined(settings.SelectionPresentation)
                ? settings.SelectionPresentation : Core.Selection.SelectionPresentation.Toolbar,
            TranslationDomain = Enum.IsDefined(settings.TranslationDomain)
                ? settings.TranslationDomain : Core.Translation.TranslationDomain.Auto,
            ActiveTranslationProfileId = activeId,
            ReviewProfileId = profiles.Any(p => p.Id == settings.ReviewProfileId) ? settings.ReviewProfileId : "",
            LatexTranslationProfileId = profiles.Any(profile =>
                string.Equals(profile.Id, settings.LatexTranslationProfileId,
                    StringComparison.Ordinal))
                ? settings.LatexTranslationProfileId : string.Empty,
            TranslationProfiles = profiles.ToArray(),
            BaseUrl = activeProfile.BaseUrl,
            Model = activeProfile.Model,
            UseDeepSeekNonThinking =
                activeProfile.ThinkingMode == ThinkingMode.Disabled,
            OcrHotkey = ocrHotkey,
            ChineseToEnglishHotkey = englishHotkey,
            // 读与写都经过这里，所以损坏的记忆尺寸在两个方向上都会被清掉。
            CardSize = CardSizePolicy.Sanitize(settings.CardSize)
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
