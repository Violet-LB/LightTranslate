using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 输入行：抽取层把词聚成行后交给 <see cref="DocumentTextBlockBuilder"/>。
/// </summary>
public sealed record DocumentTextLine(
    int PageNumber,
    string Text,
    ScreenRect Rect,
    DocumentBlockStyle Style,
    IReadOnlyList<ScreenRect> WordRects)
{
    /// <summary>
    /// 页面宽度（点）。表格判定要用"单元宽度 ÷ 页宽"区分表格单元与正文长句，
    /// 而"行宽"在短行上会给出错误的参照。0 表示未知。
    /// </summary>
    public double PageWidth { get; init; }
}

/// <summary>
/// 输入词：PDF 抽取的最小单位。
/// </summary>
public readonly record struct DocumentWord(
    string Text,
    ScreenRect Rect,
    DocumentBlockStyle Style,
    bool IsMathFont,
    bool IsUnresolvedCid);
