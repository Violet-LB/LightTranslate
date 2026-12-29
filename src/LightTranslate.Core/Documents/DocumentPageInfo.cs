using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 页面几何信息。默认坐标系原点在左上角、单位为 PDF 点。
/// </summary>
public sealed record DocumentPageInfo(
    int PageNumber,
    ScreenRect MediaBox)
{
    /// <summary>栏间空白带的 X 范围；空数组表示未检出分栏（单栏或无法判定）。</summary>
    public IReadOnlyList<ScreenRect> ColumnGutters { get; init; } = [];

    public double Width => MediaBox.Width;

    public double Height => MediaBox.Height;

    /// <summary>该页是否存在可用文本层。false 时抽取层应走 OCR 兜底。</summary>
    public bool HasTextLayer { get; init; } = true;
}
