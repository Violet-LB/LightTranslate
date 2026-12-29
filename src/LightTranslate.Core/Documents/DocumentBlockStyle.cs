namespace LightTranslate.Core.Documents;

/// <summary>
/// 块的字符样式。翻译回填时用于挑选合适的字号与字体。
///
/// 后两项是抽取层实测的排版信息：<paramref name="FirstLineIndentPoints"/> 是
/// 原文块首行相对块左缘的缩进（点，正文段落的"首行缩进"）；<paramref name="LineSpacingRatio"/>
/// 是原文行距 ÷ 字号。0 表示未知，导出回填时退回默认值。
/// </summary>
public readonly record struct DocumentBlockStyle(
    double FontSize,
    bool Bold = false,
    bool Italic = false,
    bool Monospace = false,
    bool Centered = false,
    string FontName = "",
    int Level = 0,
    double FirstLineIndentPoints = 0,
    double LineSpacingRatio = 0)
{
    public static readonly DocumentBlockStyle Empty = new(0);
}
