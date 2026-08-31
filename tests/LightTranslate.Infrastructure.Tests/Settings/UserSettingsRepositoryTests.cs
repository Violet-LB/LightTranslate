using System.Text;
using System.IO;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Settings;

public sealed class UserSettingsRepositoryTests
{
    [Fact]
    public async Task SaveAsync_NeverWritesApiKeyIntoJson()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        var apiKeyStore = new MemoryApiKeyStore();
        var repository = new UserSettingsRepository(
            settingsPath,
            apiKeyStore);
        const string secret = "sk-should-never-be-json";
        var profile = new TranslationProfileSettings
        {
            Id = "test-profile",
            Name = "测试模型",
            BaseUrl = "https://example.test/v1",
            Model = "test-model",
            ThinkingMode = ThinkingMode.ProviderDefault
        };
        var snapshot = new SettingsSnapshot(
            new ApplicationSettings
            {
                ActiveTranslationProfileId = profile.Id,
                TranslationProfiles = [profile],
                Model = "test-model",
                HasCompletedOnboarding = true,
                DisabledApplications =
                [
                    "Zotero",
                    "notepad"
                ]
            },
            new Dictionary<string, string>
            {
                [profile.Id] = secret
            });

        await repository.SaveAsync(snapshot);
        var json = await File.ReadAllTextAsync(settingsPath);
        var loaded = await repository.LoadAsync();

        Assert.DoesNotContain(secret, json);
        Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(secret, apiKeyStore.Value);
        Assert.Equal("test-model", loaded.ActiveTranslationProfile.Model);
        Assert.Equal(
            ["Zotero", "notepad"],
            loaded.Settings.DisabledApplications);
        Assert.Equal(secret, loaded.ApiKey);
    }

    [Fact]
    public async Task LoadAsync_FallsBackToDefaultsForDamagedJson()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{broken");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        Assert.Equal(
            "https://api.deepseek.com",
            loaded.Settings.BaseUrl);
        Assert.Equal("deepseek-v4-flash", loaded.Settings.Model);
        Assert.Equal("F8", loaded.Settings.OcrHotkey);
    }

    [Fact]
    public async Task LoadAsync_AddsRecommendedDisableListToLegacySettings()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """
            {
              "model": "legacy-model",
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore("legacy-key"));

        var loaded = await repository.LoadAsync();

        Assert.Equal("legacy-model", loaded.Settings.Model);
        Assert.Single(loaded.Settings.TranslationProfiles);
        Assert.Equal(
            "legacy-model",
            loaded.ActiveTranslationProfile.Model);
        Assert.Equal(
            ThinkingMode.Disabled,
            loaded.ActiveTranslationProfile.ThinkingMode);
        Assert.Equal("legacy-key", loaded.ApiKey);
        Assert.Equal(
            ["WindowsTerminal", "cmd", "powershell", "pwsh"],
            loaded.Settings.DisabledApplications);
    }

    [Theory]
    [InlineData("Ctrl+Shift+O", "F8")]
    [InlineData("F12", "F8")]
    [InlineData("f9", "F9")]
    public async Task LoadAsync_NormalizesOcrHotkeyToSingleFunctionKey(
        string storedHotkey,
        string expectedHotkey)
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            $$"""
            {
              "ocrHotkey": "{{storedHotkey}}",
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        Assert.Equal(expectedHotkey, loaded.Settings.OcrHotkey);
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripsMultipleProfilesAndKeys()
    {
        using var directory = new TemporaryDirectory();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            new MemoryApiKeyStore());
        var profiles = new[]
        {
            new TranslationProfileSettings
            {
                Id = "deepseek",
                Name = "DeepSeek",
                BaseUrl = "https://api.deepseek.com",
                Model = "deepseek-chat",
                ThinkingMode = ThinkingMode.Disabled
            },
            new TranslationProfileSettings
            {
                Id = "glm",
                Name = "GLM 翻译",
                BaseUrl =
                    "https://open.bigmodel.cn/api/paas/v4",
                Model = "glm-5.2",
                ThinkingMode = ThinkingMode.Enabled,
                ReasoningEffort = ReasoningEffortLevel.High
            }
        };
        var snapshot = new SettingsSnapshot(
            new ApplicationSettings
            {
                ActiveTranslationProfileId = "glm",
                TranslationProfiles = profiles
            },
            new Dictionary<string, string>
            {
                ["deepseek"] = "deepseek-key",
                ["glm"] = "glm-key"
            });

        await repository.SaveAsync(snapshot);
        var loaded = await repository.LoadAsync();

        Assert.Equal(2, loaded.Settings.TranslationProfiles.Length);
        Assert.Equal("glm", loaded.Settings.ActiveTranslationProfileId);
        Assert.Equal("glm-5.2", loaded.ActiveTranslationProfile.Model);
        Assert.Equal(
            ThinkingMode.Enabled,
            loaded.ActiveTranslationProfile.ThinkingMode);
        Assert.Equal(
            ReasoningEffortLevel.High,
            loaded.ActiveTranslationProfile.ReasoningEffort);
        Assert.Equal("glm-key", loaded.ApiKey);
        Assert.Equal("deepseek-key", loaded.GetApiKey("deepseek"));
    }

    [Fact]
    public async Task DpapiApiKeyStore_RoundTripsForCurrentUser()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "credentials.dat");
        var store = new DpapiApiKeyStore(path);
        const string secret = "sk-dpapi-round-trip";

        await store.WriteAsync(secret, CancellationToken.None);
        var encrypted = await File.ReadAllBytesAsync(path);
        var restored = await store.ReadAsync(CancellationToken.None);

        Assert.Equal(secret, restored);
        Assert.DoesNotContain(
            secret,
            Encoding.UTF8.GetString(encrypted));
    }

    private sealed class MemoryApiKeyStore : IApiKeyStore
    {
        internal MemoryApiKeyStore(string value = "")
        {
            Value = value;
        }

        internal string Value { get; private set; }

        public Task<string> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(Value);

        public Task WriteAsync(
            string apiKey,
            CancellationToken cancellationToken)
        {
            Value = apiKey;
            return Task.CompletedTask;
        }
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"LightTranslate.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
