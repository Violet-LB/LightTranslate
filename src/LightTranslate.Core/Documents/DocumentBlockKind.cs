namespace LightTranslate.Core.Documents;

/// <summary>
/// 文档块类型。决定"翻译什么、保留什么"以及各自的排版方式。
/// </summary>
public enum DocumentBlockKind
{
    /// <summary>文档主标题。</summary>
    Title,

    /// <summary>章节标题（Markdown 的 ## 及以下，PDF 的各级标题）。</summary>
    Heading,

    /// <summary>正文段落，唯一被大量翻译的类别。</summary>
    Body,

    /// <summary>列表项（≤ 3 行），可能批量翻译。</summary>
    ListItem,

    /// <summary>引用块。</summary>
    Quote,

    /// <summary>图注（图下方/上方说明文字）。必须翻译。</summary>
    FigureCaption,

    /// <summary>表注（表格上方/下方的标题行）。必须翻译。</summary>
    TableCaption,

    /// <summary>表内说明行（Note. / 注： / Source: 起始）。必须翻译。</summary>
    TableNote,

    /// <summary>表格数据。不翻译。</summary>
    Table,

    /// <summary>图片。不翻译。</summary>
    Figure,

    /// <summary>文档内链接文字（PDF 的 Citations 行、Markdown 的裸链接）。</summary>
    Reference,

    /// <summary>代码块。不翻译。</summary>
    Code,

    /// <summary>独立公式块。不翻译。</summary>
    Formula,

    // 追加在末尾，兼容已存入文献库的枚举值。
    Author, Abstract, Keywords, AuthorNote
}
