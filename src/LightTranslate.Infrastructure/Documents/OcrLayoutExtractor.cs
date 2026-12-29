using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// 图像型（扫描）PDF 的 OCR 兜底：把一页渲染成 PNG 交给现有
/// <see cref="IOcrService"/>，再把识别文本切成块。
///
/// OCR 只返回整页文本，没有词框，因此块的矩形是按"行数比例"在页面内均匀铺开的
/// 估算值：够用来做遮盖与译文回填，不追求与原图逐行对齐。真正带坐标的文字仍然
/// 走 PdfPig 的正常路径。
/// </summary>
internal static class OcrLayoutExtractor
{
    /// <summary>文本区的页边距比例（左右与上下相同）。</summary>
    public const double MarginRatio = 0.08;

    /// <summary>单个 OCR 段落的最大行数：超过就切块，避免整页挤成一个请求。</summary>
    public const int MaxLinesPerParagraph = 12;

    /// <summary>单个 OCR 段落的最大字符数。</summary>
    public const int MaxCharactersPerParagraph = 1200;

    /// <summary>识别一页。失败只返回警告文案，不抛异常（取消除外）。</summary>
    public static async Task<OcrPageExtraction> ExtractAsync(
        string path,
        int pageNumber,
        ScreenRect pageBox,
        IOcrService ocrService,
        PdfPageRenderer renderer,
        CancellationToken cancellationToken)
    {
        var scale = PdfLayoutExtractor.OcrRenderScale;
        var png = renderer.RenderPagePng(path, pageNumber, scale);
        if (png is null || png.Length == 0)
        {
            return new OcrPageExtraction(
                [],
                $"第 {pageNumber} 页渲染失败，OCR 兜底已跳过。");
        }

        OcrRecognitionResult result;
        try
        {
            // OcrImage 的宽高按渲染缩放折算（PDFium 的像素尺寸就是点数 × 缩放取整）。
            using var image = new OcrImage(
                png,
                Math.Max(1, (int)Math.Round(pageBox.Width * scale)),
                Math.Max(1, (int)Math.Round(pageBox.Height * scale)));
            result = await ocrService
                .RecognizeAsync(image, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (OcrException exception)
        {
            return new OcrPageExtraction(
                [],
                $"第 {pageNumber} 页 OCR 未能识别文字（{exception.UserMessage}）。");
        }
        catch (Exception exception)
        {
            return new OcrPageExtraction(
                [],
                $"第 {pageNumber} 页 OCR 识别失败（{Describe(exception)}）。");
        }

        var paragraphs = BuildParagraphs(result.Text, pageBox);
        return new OcrPageExtraction(
            paragraphs,
            paragraphs.Count == 0
                ? $"第 {pageNumber} 页 OCR 没有返回可用文字。"
                : string.Empty);
    }

    /// <summary>把整页识别文本切成段落，并按行数比例铺开各自的矩形。</summary>
    private static IReadOnlyList<ExtractedParagraph> BuildParagraphs(
        string text,
        ScreenRect pageBox)
    {
        var normalized = OcrTextPolicy.Normalize(text);
        if (normalized.Length == 0)
        {
            return [];
        }

        var chunks = new List<IReadOnlyList<string>>();
        foreach (var block in normalized.Split(
                     "\n\n",
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var chunk = new List<string>();
            var characters = 0;
            foreach (var raw in block.Split(
                         '\n',
                         StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (chunk.Count >= MaxLinesPerParagraph ||
                    characters + line.Length > MaxCharactersPerParagraph)
                {
                    if (chunk.Count > 0)
                    {
                        chunks.Add(chunk);
                        chunk = [];
                        characters = 0;
                    }
                }

                chunk.Add(line);
                characters += line.Length;
            }

            if (chunk.Count > 0)
            {
                chunks.Add(chunk);
            }
        }

        if (chunks.Count == 0)
        {
            return [];
        }

        var totalLines = Math.Max(1, chunks.Sum(chunk => chunk.Count));
        var left = pageBox.Width * MarginRatio;
        var width = Math.Max(1, pageBox.Width * (1 - (2 * MarginRatio)));
        var available = Math.Max(1, pageBox.Height * (1 - (2 * MarginRatio)));
        var lineHeight = available / totalLines;

        var paragraphs = new List<ExtractedParagraph>(chunks.Count);
        var top = pageBox.Height * MarginRatio;
        foreach (var chunk in chunks)
        {
            var height = chunk.Count * lineHeight;
            var paragraphText = DocumentTextBlockBuilder.BuildParagraphText(
                chunk.ToArray());
            paragraphs.Add(new ExtractedParagraph(
                paragraphText,
                paragraphText,
                new ScreenRect(left, top, width, height),
                new DocumentBlockStyle(
                    Math.Clamp(lineHeight * 0.72, 6, 16),
                    Centered: false,
                    FontName: "ocr"),
                [],
                0,
                0));
            top += height;
        }

        return paragraphs;
    }

    private static string Describe(Exception exception)
    {
        var message = (exception.Message ?? string.Empty).Trim();
        if (message.Length > 120)
        {
            message = message[..120] + "…";
        }

        return message.Length == 0 ? exception.GetType().Name : message;
    }
}

/// <summary>OCR 兜底的一页结果。</summary>
internal sealed record OcrPageExtraction(
    IReadOnlyList<ExtractedParagraph> Paragraphs,
    string Warning);
