namespace LightTranslate.Core.Documents;

/// <summary>
/// 页面位图。像素格式固定为 BGRA32（PDFium 与 WPF 都能直接消费，无需转换）。
/// </summary>
public sealed record DocumentBitmap(
    int WidthPixels,
    int HeightPixels,
    int Stride,
    byte[] Pixels,
    double Scale)
{
    /// <summary>位图尺寸 ÷ <see cref="Scale"/> 得到页面点尺寸。</summary>
    public double PageWidthPoints => Scale <= 0 ? WidthPixels : WidthPixels / Scale;

    public double PageHeightPoints => Scale <= 0 ? HeightPixels : HeightPixels / Scale;
}

/// <summary>
/// 把文档页渲染成位图的端口。文本层与图片像素都来自这里，覆盖层也画在它上面。
/// </summary>
public interface IDocumentPageRenderer
{
    /// <summary>
    /// 渲染一页。<paramref name="scale"/> 是"位图像素 ÷ PDF 点"，1.0 约等于 72 DPI，
    /// 屏幕阅读推荐 1.75–2.0。
    /// </summary>
    DocumentBitmap? RenderPage(
        string path,
        DocumentKind kind,
        int pageNumber,
        double scale);
}
