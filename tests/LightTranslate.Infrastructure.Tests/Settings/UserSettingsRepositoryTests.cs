using System.Text;
using System.IO;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Storage;
using LightTranslate.Infrastructure.Translation;

namespace LightTranslate.Infrastructure.Tests.Settings;

public sealed class UserSettingsRepositoryTests
{
    [Theory]
    [InlineData("F8", "f7", "F7")]
    [InlineData("F8", "invalid", "F9")]
    [InlineData("F8", "F8", "F9")]
    [InlineData("F9", "F9", "F10")]
    public async Task EnglishHotkey_RoundTripsWithoutConflictingWithOcr(
        string ocr, string english, string expected)
    {
        using var directory = new TemporaryDirectory();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"), new MemoryApiKeyStore());
        await repository.SaveAsync(new SettingsSnapshot(new ApplicationSettings
        {
            OcrHotkey = ocr,
            ChineseToEnglishHotkey = english
        }, new Dictionary<string, string>()));
        var loaded = await repository.LoadAsync();
        Assert.Equal(ocr, loaded.Settings.OcrHotkey);
        Assert.Equal(expected, loaded.Settings.ChineseToEnglishHotkey);
    }

    [Theory]
    [InlineData("F8", "F9")]
    [InlineData("F9", "F10")]
    public async Task EnglishHotkey_UpgradesLegacySettingsWithoutTakingOcrKey(
        string ocr, string english)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(path, $$"""{"ocrHotkey":"{{ocr}}"}""");
        var repository = new UserSettingsRepository(path, new MemoryApiKeyStore());
        var loaded = await repository.LoadAsync();
        Assert.Equal(ocr, loaded.Settings.OcrHotkey);
        Assert.Equal(english, loaded.Settings.ChineseToEnglishHotkey);
    }

    [Theory]
    [InlineData("vision", "vision", "vision-key")]
    [InlineData("", "text", "text-key")]
    [InlineData("deleted-profile", "text", "text-key")]
    public async Task FormulaProfile_RoundTripsAndUsesItsOwnCredentials(
        string selectedId, string expectedId, string expectedKey)
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        var repository = new UserSettingsRepository(path, new MemoryApiKeyStore());
        var snapshot = new SettingsSnapshot(new ApplicationSettings
        {
            ActiveTranslationProfileId = "text",
            LatexTranslationProfileId = selectedId,
            LatexSendScreenshot = false,
            TranslationProfiles =
            [
                new() { Id = "text", Model = "text-model", BaseUrl = "https://text.test/v1" },
                new()
                {
                    Id = "vision", Model = "vision-model", BaseUrl = "https://vision.test/v1",
                    ThinkingMode = ThinkingMode.ProviderDefault,
                    ReasoningEffort = ReasoningEffortLevel.Low
                }
            ]
        }, new Dictionary<string, string>
        {
            ["text"] = "text-key", ["vision"] = "vision-key"
        });
        await repository.SaveAsync(snapshot);
        var loaded = await repository.LoadAsync();
        var options = loaded.CreateTranslationOptions(forLatex: true);
        Assert.Equal(expectedId, loaded.LatexTranslationProfile.Id);
        Assert.Equal(expectedKey, options.ApiKey);
        Assert.Equal(expectedId + "-model", options.Model);
        Assert.Equal($"https://{expectedId}.test/v1", options.BaseUrl);
        Assert.Equal("text-key", loaded.CreateTranslationOptions().ApiKey);
        Assert.False(loaded.Settings.LatexSendScreenshot);
        var json = await File.ReadAllTextAsync(path);
        Assert.DoesNotContain("vision-key", json);
        Assert.DoesNotContain("text-key", json);
        if (selectedId == "vision")
        {
            Assert.Equal(ThinkingMode.ProviderDefault, options.ThinkingMode);
            Assert.Equal(ReasoningEffortLevel.Low, options.ReasoningEffort);
        }
    }

    [Fact]
    public async Task SelectionPreferencesAndReviewer_RoundTripWithoutCredentialsOrShortcutCollisions()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "settings.json");
        var repo = new UserSettingsRepository(path, new MemoryApiKeyStore());
        var snapshot = new SettingsSnapshot(new ApplicationSettings
        {
            ActiveTranslationProfileId = "text", ReviewProfileId = "review",
            TranslationProfiles = [new() { Id = "text", Model = "fast" }, new() { Id = "review", Model = "quality" }],
            DocumentHotkey = "Ctrl+Alt+Q", SelectionHotkey = "ctrl+alt+q",
            SelectionPresentation = Core.Selection.SelectionPresentation.ShortcutOnly,
            TranslationDomain = Core.Translation.TranslationDomain.Medical,
            PreferLocalWords = false, CleanPdfSelections = false, IncludeChineseSelections = false
        }, new Dictionary<string, string> { ["text"] = "text-key", ["review"] = "review-key" });
        await repo.SaveAsync(snapshot);
        var result = await repo.LoadAsync();
        Assert.Equal("fast", result.CreateTranslationOptions().Model);
        Assert.Equal("quality", result.CreateTranslationOptions(forReview: true).Model);
        Assert.Equal("review-key", result.CreateTranslationOptions(forReview: true).ApiKey);
        Assert.NotEqual(result.Settings.DocumentHotkey, result.Settings.SelectionHotkey);
        Assert.Equal(Core.Selection.SelectionPresentation.ShortcutOnly, result.Settings.SelectionPresentation);
        Assert.Equal(Core.Translation.TranslationDomain.Medical, result.CreateTranslationOptions().Domain);
        Assert.False(result.Settings.CleanPdfSelections);
        Assert.False(result.Settings.PreferLocalWords);
        Assert.False(result.Settings.IncludeChineseSelections);
        Assert.DoesNotContain("review-key", await File.ReadAllTextAsync(path));
    }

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

    [Fact]
    public async Task LoadAsync_MissingLatexScreenshotKey_DefaultsToOn()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """
            {
              "ocrHotkey": "F8",
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        // 1.4.0 起默认开启：截图仍然只在用户点击「转 LaTeX」时发送，且不写磁盘。
        Assert.True(loaded.Settings.LatexSendScreenshot);
    }

    [Fact]
    public async Task LoadAsync_ExplicitFalseLatexScreenshotKey_StaysOff()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """
            {
              "ocrHotkey": "F8",
              "latexSendScreenshot": false,
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        // 默认值只在键缺失时生效。旧版本显式存过 false 的文件不能被升级翻转——
        // 那是用户在设置页看得见、亲手做过的选择。
        Assert.False(loaded.Settings.LatexSendScreenshot);
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripsExplicitFalseLatexScreenshot()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());
        var loaded = await repository.LoadAsync();

        await repository.SaveAsync(loaded with
        {
            Settings = loaded.Settings with
            {
                LatexSendScreenshot = false
            }
        });
        var reloaded = await repository.LoadAsync();

        // 防「日后有人在 NormalizeSettings 里把开关强制改回 true」的回归。
        Assert.False(reloaded.Settings.LatexSendScreenshot);
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripsCardSize()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());
        var loaded = await repository.LoadAsync();

        await repository.SaveAsync(loaded with
        {
            Settings = loaded.Settings with
            {
                RememberCardSize = true,
                CardSize = new ScreenSize(700, 600)
            }
        });
        var reloaded = await repository.LoadAsync();

        Assert.True(reloaded.Settings.RememberCardSize);
        Assert.Equal(new ScreenSize(700, 600), reloaded.Settings.CardSize);
    }

    [Fact]
    public async Task LoadAsync_MissingCardSizeKey_LeavesItNull()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """
            {
              "ocrHotkey": "F8",
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        // 没有记忆尺寸时 CardSizePolicy.Resolve 返回 null，行为与升级前一致。
        Assert.Null(loaded.Settings.CardSize);
        Assert.False(loaded.Settings.RememberCardSize);
    }

    [Theory]
    [InlineData("""{"width": 0, "height": 600}""")]
    [InlineData("""{"width": 700, "height": 0}""")]
    [InlineData("""{"width": -100, "height": 600}""")]
    [InlineData("""{"width": 99, "height": 600}""")]
    [InlineData("""{"width": 700, "height": 4001}""")]
    [InlineData("""{"width": 99999, "height": 99999}""")]
    public async Task LoadAsync_AbsurdCardSize_IsDiscarded(
        string cardSize)
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            $$"""
            {
              "cardSize": {{cardSize}},
              "hasCompletedOnboarding": true
            }
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        Assert.Null(loaded.Settings.CardSize);
    }

    [Fact]
    public async Task SaveAsync_AbsurdCardSize_IsNotWritten()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());
        var loaded = await repository.LoadAsync();

        await repository.SaveAsync(loaded with
        {
            Settings = loaded.Settings with
            {
                CardSize = new ScreenSize(99999, 99999)
            }
        });
        var reloaded = await repository.LoadAsync();

        // NormalizeSettings 在写入路径上也跑，所以荒谬值不会落到磁盘。
        Assert.Null(reloaded.Settings.CardSize);
    }

    [Fact]
    public async Task SaveAndLoadAsync_RoundTripsLatexScreenshotSwitch()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());
        var loaded = await repository.LoadAsync();

        await repository.SaveAsync(loaded with
        {
            Settings = loaded.Settings with
            {
                LatexSendScreenshot = true
            }
        });
        var reloaded = await repository.LoadAsync();

        Assert.True(reloaded.Settings.LatexSendScreenshot);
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

        Assert.Equal(CredentialReadStatus.Loaded, restored.Status);
        Assert.Equal(secret, restored.Payload);
        Assert.DoesNotContain(
            secret,
            Encoding.UTF8.GetString(encrypted));
    }

    [Fact]
    public async Task LoadAsync_PreservesUnreadableSettingsFileInsteadOfDiscardingIt()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{broken");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        var loaded = await repository.LoadAsync();

        Assert.Equal(StorageLoadStatus.Recovered, repository.LoadStatus);
        Assert.True(repository.RecoveredFromUnreadableFile);
        Assert.NotNull(repository.LastBackupPath);
        Assert.True(File.Exists(repository.LastBackupPath));
        Assert.Equal(
            "{broken",
            await File.ReadAllTextAsync(repository.LastBackupPath!));
        Assert.False(File.Exists(settingsPath));
        Assert.Equal(
            "https://api.deepseek.com",
            loaded.Settings.BaseUrl);
    }

    [Fact]
    public async Task SaveAsync_AfterRecoveredLoad_KeepsKeysOfUnknownProfiles()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{broken");
        var apiKeyStore = new MemoryApiKeyStore(
            """
            {"version":2,"apiKeys":{"glm":"glm-secret"}}
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            apiKeyStore);

        var loaded = await repository.LoadAsync();
        Assert.Equal("glm-secret", loaded.GetApiKey("glm"));

        // 重建后的 profile 集合只有一个默认项，不能据此把 "glm" 的 Key 当成孤儿删掉。
        await repository.SaveAsync(loaded);

        Assert.Contains("glm-secret", apiKeyStore.Value);
    }

    [Fact]
    public async Task SaveAsync_KeepsKeysForProfilesOutsideTheCurrentSet()
    {
        using var directory = new TemporaryDirectory();
        var apiKeyStore = new MemoryApiKeyStore();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            apiKeyStore);
        await repository.LoadAsync();
        var snapshot = SettingsSnapshot.CreateDefault();

        // 仓储不再自行判断「孤儿凭据」。清理发生在设置窗口：它只把当前配置的
        // Key 交给仓储，删除配置本身就已经把对应 Key 排除掉了。
        await repository.SaveAsync(snapshot with
        {
            ApiKeys = new Dictionary<string, string>
            {
                [snapshot.ActiveTranslationProfile.Id] = "current-key",
                ["removed-profile"] = "orphan-key"
            }
        });

        Assert.Contains("current-key", apiKeyStore.Value);
        Assert.Contains("orphan-key", apiKeyStore.Value);
    }

    [Fact]
    public async Task SaveAsync_AfterRecoveredLoad_KeepsKeysTheCallerCannotKnowAbout()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{broken");
        var apiKeyStore = new MemoryApiKeyStore(
            """
            {"version":2,"apiKeys":{"glm":"glm-secret"}}
            """);
        var repository = new UserSettingsRepository(
            settingsPath,
            apiKeyStore);
        await repository.LoadAsync();

        // 模拟真实入口：设置窗口用「重建后的 profile 列表」构造字典，所以它
        // 不可能包含 glm 的 Key。仓储必须把加载时读到的 Key 并回去，否则
        // 用户点一次保存，凭据就被整份覆写成空文档且无备份可恢复。
        var rebuiltBySettingsWindow = SettingsSnapshot.CreateDefault();
        Assert.DoesNotContain(
            "glm",
            rebuiltBySettingsWindow.ApiKeys.Keys);

        await repository.SaveAsync(rebuiltBySettingsWindow);

        Assert.Contains("glm-secret", apiKeyStore.Value);
    }

    [Fact]
    public async Task SaveAsync_ClearsKeysOnceTheCredentialWasWrittenAgain()
    {
        using var directory = new TemporaryDirectory();
        var apiKeyStore = new UnreadableApiKeyStore();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            apiKeyStore);
        await repository.LoadAsync();
        var snapshot = SettingsSnapshot.CreateDefault();
        var profileId = snapshot.ActiveTranslationProfile.Id;

        await repository.SaveAsync(snapshot with
        {
            ApiKeys = new Dictionary<string, string>
            {
                [profileId] = "sk-new"
            }
        });
        Assert.Equal(
            CredentialReadStatus.Loaded,
            repository.CredentialStatus);

        // 写入成功后护栏必须解除，否则「清空 API Key」会被静默丢弃，
        // 重启后旧 Key 又从磁盘复活。
        await repository.SaveAsync(snapshot);

        Assert.Equal(2, apiKeyStore.WriteCount);
        Assert.DoesNotContain("sk-new", apiKeyStore.LastPayload);
    }

    [Fact]
    public async Task LoadAsync_RefusesWritesWithoutMovingALockedFile()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(
            settingsPath,
            """{"model":"kept-model"}""");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        // 独占打开模拟「被其他程序占用」：文件很可能完好，只是此刻读不出来。
        using (new FileStream(
                   settingsPath,
                   FileMode.Open,
                   FileAccess.ReadWrite,
                   FileShare.None))
        {
            await repository.LoadAsync();

            Assert.Equal(
                StorageLoadStatus.Unreadable,
                repository.LoadStatus);
            Assert.True(repository.IsWriteRefused);
            Assert.Null(repository.LastBackupPath);
            Assert.True(File.Exists(settingsPath));
        }
    }

    [Fact]
    public async Task LoadAsync_ReportsUnreadableCredentialInsteadOfEmptyKeys()
    {
        using var directory = new TemporaryDirectory();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            new UnreadableApiKeyStore());

        var loaded = await repository.LoadAsync();

        Assert.Equal(CredentialReadStatus.Failed, repository.CredentialStatus);
        Assert.True(repository.HasUnreadableCredential);
        Assert.Empty(loaded.ApiKeys);
    }

    [Fact]
    public async Task SaveAsync_KeepsCredentialFileWhenItCannotBeDecrypted()
    {
        using var directory = new TemporaryDirectory();
        var apiKeyStore = new UnreadableApiKeyStore();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            apiKeyStore);
        await repository.LoadAsync();

        await repository.SaveAsync(SettingsSnapshot.CreateDefault());

        // 内存里没有任何 Key 时写入会覆盖掉唯一还可能被抢救的密文。
        Assert.Equal(0, apiKeyStore.WriteCount);
    }

    [Fact]
    public async Task SaveAsync_WritesCredentialsOnceTheUserSuppliesAKey()
    {
        using var directory = new TemporaryDirectory();
        var apiKeyStore = new UnreadableApiKeyStore();
        var repository = new UserSettingsRepository(
            Path.Combine(directory.Path, "settings.json"),
            apiKeyStore);
        await repository.LoadAsync();
        var snapshot = SettingsSnapshot.CreateDefault();
        var profileId = snapshot.ActiveTranslationProfile.Id;

        await repository.SaveAsync(snapshot with
        {
            ApiKeys = new Dictionary<string, string>
            {
                [profileId] = "sk-user-supplied"
            }
        });

        Assert.Equal(1, apiKeyStore.WriteCount);
    }

    [Fact]
    public async Task SaveAsync_IsRefusedWhenTheOriginalCannotBePreserved()
    {
        using var directory = new TemporaryDirectory();
        var settingsPath = Path.Combine(directory.Path, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{broken");
        var repository = new UserSettingsRepository(
            settingsPath,
            new MemoryApiKeyStore());

        // 独占打开让读取与改名同时失败，构造出「读了但备份不了」的真实现场。
        using (new FileStream(
                   settingsPath,
                   FileMode.Open,
                   FileAccess.ReadWrite,
                   FileShare.None))
        {
            await repository.LoadAsync();
            Assert.Equal(
                StorageLoadStatus.Unreadable,
                repository.LoadStatus);

            await Assert.ThrowsAsync<StorageWriteRefusedException>(
                () => repository.SaveAsync(
                    SettingsSnapshot.CreateDefault()));
        }
    }

    private sealed class MemoryApiKeyStore : IApiKeyStore
    {
        internal MemoryApiKeyStore(string value = "")
        {
            Value = value;
        }

        internal string Value { get; private set; }

        internal int WriteCount { get; private set; }

        public Task<CredentialReadResult> ReadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(CredentialReadResult.Loaded(Value));

        public Task WriteAsync(
            string payload,
            CancellationToken cancellationToken)
        {
            Value = payload;
            WriteCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class UnreadableApiKeyStore : IApiKeyStore
    {
        internal int WriteCount { get; private set; }

        internal string LastPayload { get; private set; } = string.Empty;

        public Task<CredentialReadResult> ReadAsync(
            CancellationToken cancellationToken) =>
            Task.FromResult(CredentialReadResult.Failed);

        public Task WriteAsync(
            string payload,
            CancellationToken cancellationToken)
        {
            WriteCount++;
            LastPayload = payload;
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
