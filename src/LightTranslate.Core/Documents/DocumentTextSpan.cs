using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 块内的一个定位片段。译文重排时，非文字片段（行内公式、脚注标记）按原坐标绘制，
/// 文字部分由译文替换，从而避免模型改写公式。
/// </summary>
public sealed record DocumentTextSpan(
    string Text,
    ScreenRect Rect,
    DocumentSpanKind Kind);

public enum DocumentSpanKind
{
    /// <summary>普通文字，会被译文替换。</summary>
    Text,

    /// <summary>行内公式，原样保留。</summary>
    InlineFormula,

    /// <summary>脚注或引用标记，原样保留。</summary>
    Marker,

    /// <summary>不可解析的片段（CID 乱码），保留原文并标注。</summary>
    Unresolved
}
