namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档阅读器的视图档位。
/// </summary>
public enum DocumentViewMode
{
    /// <summary>左原文页图、右译文页，同一页左右并排（默认）。</summary>
    SideBySide,

    /// <summary>只看译文页，铺满窗口。</summary>
    TranslationOnly,

    /// <summary>只看原文页图。</summary>
    SourceOnly
}

/// <summary>视图档位的中文说明与解析，供设置页与窗口共用。</summary>
public static class DocumentViewModePolicy
{
    public const DocumentViewMode Default = DocumentViewMode.SideBySide;

    public static string Describe(DocumentViewMode mode) => mode switch
    {
        DocumentViewMode.TranslationOnly => "只看译文",
        DocumentViewMode.SourceOnly => "只看原文",
        _ => "左右对照"
    };

    public static IReadOnlyList<DocumentViewMode> All =>
    [
        DocumentViewMode.SideBySide,
        DocumentViewMode.TranslationOnly,
        DocumentViewMode.SourceOnly
    ];

    public static DocumentViewMode Parse(string? value) => value switch
    {
        "TranslationOnly" => DocumentViewMode.TranslationOnly,
        "SourceOnly" => DocumentViewMode.SourceOnly,
        _ => Default
    };
}
