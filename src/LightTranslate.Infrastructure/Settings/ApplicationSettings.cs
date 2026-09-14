using LightTranslate.Infrastructure.Translation;
using LightTranslate.Core.Geometry;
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

    // 隐私开关，默认开启：点击卡片上的「转 LaTeX」会把当次框选截图以 base64
    // 发给用户配置的翻译服务（该模型必须支持图像输入）。截图仍然只在用户主动
    // 点击时发送，且不写磁盘。旧版本已显式存过 false 的文件会保持 false——
    // 属性初始值只在 JSON 里缺少该键时生效，不会翻转用户看得见的选择。
    public bool LatexSendScreenshot { get; init; } = true;

    // 用户拖动卡片边缘定下的大小（DIP，全局一份，不区分卡片类型）。位置与
    // 钉住状态仍然不落盘。null 表示从未记过。
    public bool RememberCardSize { get; init; }

    public ScreenSize? CardSize { get; init; }

    public bool FollowSystemTheme { get; init; } = true;

    public bool StartWithWindows { get; init; }

    public bool HasCompletedOnboarding { get; init; }
}
