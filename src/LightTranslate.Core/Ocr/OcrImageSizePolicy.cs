namespace LightTranslate.Core.Ocr;

/// <summary>
/// 送给本机 OCR 与视觉模型的图像尺寸策略：像素面积上限，以及小区域放大。
/// </summary>
public static class OcrImageSizePolicy
{
    /// <summary>截图与放大后图像的像素面积上限（4000 万）。</summary>
    public const double MaximumPixelArea = 40_000_000;

    /// <summary>不超过这个面积的框选才放大，例如 450×450。</summary>
    public const long MaximumUpscaleArea = 200_000;

    /// <summary>
    /// 放大后的单边上限。Core 不引用 Windows SDK，这里是
    /// OcrEngine.MaxImageDimension 的镜像常量：超过它 Windows OCR 会直接
    /// 拒绝，白白多跑一次 Tesseract 回退。
    /// </summary>
    public const int MaximumDimension = 10_000;

    public const int UpscaleFactor = 2;

    /// <summary>
    /// 该区域是否应放大；返回 false 时按原尺寸编码。
    /// </summary>
    public static bool TryGetUpscaledSize(
        int width,
        int height,
        out int scaledWidth,
        out int scaledHeight)
    {
        scaledWidth = 0;
        scaledHeight = 0;

        if (width <= 0 || height <= 0)
        {
            return false;
        }

        // 全程按 long 算：width * UpscaleFactor 在病态输入下会溢出 int。
        var scaled = (long)width * UpscaleFactor;
        var scaledTall = (long)height * UpscaleFactor;
        if (scaled > MaximumDimension || scaledTall > MaximumDimension)
        {
            return false;
        }

        if ((long)width * height > MaximumUpscaleArea)
        {
            return false;
        }

        // 目前不构成约束（4 × 20 万远小于 4000 万），写出来是为了让日后调
        // 高 MaximumUpscaleArea 时不会悄悄突破像素上限。
        if ((double)scaled * scaledTall > MaximumPixelArea)
        {
            return false;
        }

        scaledWidth = (int)scaled;
        scaledHeight = (int)scaledTall;
        return true;
    }
}
