using System.Text.Json.Serialization;
using LightTranslate.Infrastructure.Translation;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;

namespace LightTranslate.Infrastructure.Settings;

public sealed record ApplicationSettings
{
    public const string DefaultOcrHotkey = "F8";
    public const string DefaultChineseToEnglishHotkey = "F9";

    // 文档对照翻译的默认快捷键：Ctrl+Alt+D（D = Document）。
    // F8/F9 已被 OCR 与中译英占用，三键组合与既有单键不冲突。
    public const string DefaultDocumentHotkey = "Ctrl+Alt+D";

    public string ActiveTranslationProfileId { get; init; } = string.Empty;

    // 空值表示公式转换跟随当前翻译模型。
    public string LatexTranslationProfileId { get; init; } = string.Empty;
    public string ReviewProfileId { get; init; } = string.Empty;

    public TranslationProfileSettings[] TranslationProfiles { get; init; } = [];

    // These fields are retained so settings created by older versions can be
    // migrated into the first translation profile.
    public string BaseUrl { get; init; } =
        TranslationServiceOptions.DefaultBaseUrl;

    public string Model { get; init; } =
        TranslationServiceOptions.DefaultModel;

    public bool UseDeepSeekNonThinking { get; init; } = true;

    public bool IsSelectionEnabled { get; init; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SelectionPresentation SelectionPresentation { get; init; } = SelectionPresentation.Toolbar;
    public const string DefaultSelectionHotkey = "Ctrl+Alt+Q";
    public string SelectionHotkey { get; init; } = DefaultSelectionHotkey;
    public bool IncludeChineseSelections { get; init; } = true;
    public bool CleanPdfSelections { get; init; } = true;
    public bool PreferLocalWords { get; init; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public TranslationDomain TranslationDomain { get; init; } = TranslationDomain.Auto;

    public string[] DisabledApplications { get; init; } =
        SelectionAppPolicy.RecommendedDisabledApplications.ToArray();

    public string OcrHotkey { get; init; } = DefaultOcrHotkey;

    public string ChineseToEnglishHotkey { get; init; } =
        DefaultChineseToEnglishHotkey;

    // 文档对照翻译：快捷键 + 阅读器默认视图 + 默认导出格式与档位。
    // 导出格式默认 PDF（产品需求），md 是第二档。
    public string DocumentHotkey { get; init; } = DefaultDocumentHotkey;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DocumentViewMode DocumentViewMode { get; init; } =
        DocumentViewModePolicy.Default;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DocumentExportFormat DocumentExportFormat { get; init; } =
        DocumentExportPolicy.DefaultFormat;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DocumentExportContent DocumentExportContent { get; init; } =
        DocumentExportContent.Bilingual;

    // 双语 PDF 的「原/译」排布：1.8.0 默认左右并排；这里只影响 PDF 导出。
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DocumentDualLayout DocumentDualLayout { get; init; } =
        DocumentDualLayoutPolicy.Default;

    // 文档翻译引擎：默认内置；BabelDoc 走本机外部进程（AGPL，不随安装包分发）。
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public DocumentTranslationEngine DocumentTranslationEngine { get; init; } =
        DocumentTranslationEnginePolicy.Default;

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
