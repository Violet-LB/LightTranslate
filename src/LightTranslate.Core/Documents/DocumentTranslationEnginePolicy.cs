namespace LightTranslate.Core.Documents;

/// <summary>文档翻译引擎：内置轻译排版管线，或本机 BabelDOC（外部进程）。</summary>
public enum DocumentTranslationEngine
{
    BuiltIn,
    BabelDoc
}

/// <summary>引擎选项的显示名与默认值。</summary>
public static class DocumentTranslationEnginePolicy
{
    public static DocumentTranslationEngine Default => DocumentTranslationEngine.BuiltIn;

    public static IReadOnlyList<DocumentTranslationEngine> All { get; } =
    [
        DocumentTranslationEngine.BuiltIn,
        DocumentTranslationEngine.BabelDoc
    ];

    public static string Describe(DocumentTranslationEngine engine) => engine switch
    {
        DocumentTranslationEngine.BabelDoc => "BabelDOC（外部，需本机安装）",
        _ => "内置引擎（轻译排版）"
    };
}
