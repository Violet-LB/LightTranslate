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

    // 隐私开关，默认关闭：开启后点击卡片上的「转 LaTeX」会把当次框选截图
    // 以 base64 发给用户配置的翻译服务（该模型必须支持图像输入）。
    public bool LatexSendScreenshot { get; init; }

    public bool FollowSystemTheme { get; init; } = true;

    public bool StartWithWindows { get; init; }

    public bool HasCompletedOnboarding { get; init; }
}
