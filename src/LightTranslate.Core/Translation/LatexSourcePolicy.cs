namespace LightTranslate.Core.Translation;

public enum LatexSourceKind
{
    Unavailable,
    TextOnly,
    Image
}

public sealed record LatexSourceDecision(
    LatexSourceKind Kind,
    bool ImageSkippedAsTooLarge)
{
    public bool CanConvert => Kind != LatexSourceKind.Unavailable;

    public bool UseImage => Kind == LatexSourceKind.Image;
}

public static class LatexSourcePolicy
{
    // 30 秒的 HttpClient 超时覆盖整个上传过程，而 OCR 的 4000 万像素上限与
    // Windows OCR 的 MaxImageDimension 都不保护视觉请求，所以这里要有自己的预算。
    // 以 PNG 字节长度为信号：它直接决定上传耗时，也就是真正的约束。
    public const int MaximumVisionImageBytes = 2_000_000;

    public static LatexSourceDecision Evaluate(
        string? text,
        int imageByteLength,
        bool sendScreenshot)
    {
        var hasText = !string.IsNullOrWhiteSpace(text);
        var hasImage = imageByteLength > 0;
        var wantsImage = sendScreenshot && hasImage;
        var withinBudget =
            imageByteLength <= MaximumVisionImageBytes;

        if (wantsImage && withinBudget)
        {
            return new LatexSourceDecision(
                LatexSourceKind.Image,
                ImageSkippedAsTooLarge: false);
        }

        if (hasText)
        {
            return new LatexSourceDecision(
                LatexSourceKind.TextOnly,
                ImageSkippedAsTooLarge: wantsImage);
        }

        return new LatexSourceDecision(
            LatexSourceKind.Unavailable,
            ImageSkippedAsTooLarge: wantsImage);
    }
}
