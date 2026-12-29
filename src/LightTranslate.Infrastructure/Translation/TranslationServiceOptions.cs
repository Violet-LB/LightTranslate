using LightTranslate.Core.Translation;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Translation;

public sealed record TranslationServiceOptions
{
    public const string DefaultBaseUrl = "https://api.deepseek.com";
    public const string DefaultModel = "deepseek-v4-flash";

    public string ApiKey { get; init; } = string.Empty;

    public string BaseUrl { get; init; } = DefaultBaseUrl;

    public string Model { get; init; } = DefaultModel;

    public TranslationDirection Direction { get; init; } =
        TranslationDirection.EnglishToChinese;

    public ThinkingMode ThinkingMode { get; init; } =
        ThinkingMode.Disabled;

    public ReasoningEffortLevel ReasoningEffort { get; init; } =
        ReasoningEffortLevel.ProviderDefault;

    public double Temperature { get; init; } = 0.2;
    public TranslationDomain Domain { get; init; } = TranslationDomain.Auto;
    public IReadOnlyList<GlossaryEntry> PreferredTerms { get; init; } = [];

    // 文档对照翻译需要自己的 system prompt（保留 Figure/Table 编号、不翻表格单元格、
    // 公式用 LaTeX）。为 null 时按模式与方向选择既有提示词——划词、中译英、公式转写
    // 三条链路都不设置它，行为与 1.7.0 完全一致。
    public string? SystemPromptOverride { get; init; }

    // 研读问答要求一次请求返回含原文引句的 JSON，不能再交给公式整理链路改写。
    public bool SkipMathRepair { get; init; }
    public bool ProtectInlineContent { get; init; }

    public TimeSpan RequestTimeout { get; init; } = TimeSpan.FromMinutes(3);

    public TimeSpan StreamIdleTimeout { get; init; } = TimeSpan.FromSeconds(30);
}
