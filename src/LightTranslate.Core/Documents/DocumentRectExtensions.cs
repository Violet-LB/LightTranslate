using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// <see cref="ScreenRect"/> 在文档坐标系（原点左上角、单位 PDF 点）下的补充运算。
/// 通用部分已在 <see cref="ScreenRect"/> 上实现；这里只放文档场景专用的辅助方法。
/// </summary>
public static class DocumentRectExtensions
{
    /// <summary>把"页面坐标系"的矩形转换为位图像素矩形。</summary>
    public static ScreenRect ToPixels(this ScreenRect rect, double scale) =>
        new(
            rect.X * scale,
            rect.Y * scale,
            rect.Width * scale,
            rect.Height * scale);
}
