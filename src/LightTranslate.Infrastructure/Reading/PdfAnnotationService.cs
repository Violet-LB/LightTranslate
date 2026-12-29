using System.Runtime.InteropServices;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using SkiaSharp;
using UglyToad.PdfPig;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>使用原 PDF 文字层取字形，裁图直接在内存页位图上完成，无窗口截图和模型调用。</summary>
public sealed class PdfAnnotationService(IDocumentPageRenderer renderer)
{
    public Task<PageAnnotation> CaptureAsync(DocumentLayout layout, int pageNumber, ScreenRect bounds,
        AnnotationKind kind, string quote, CancellationToken token) =>
        Task.Run(() => Capture(layout, pageNumber, bounds, kind, quote, token), token);

    public Task<PageAnnotation> CaptureExcerptAsync(DocumentLayout layout, int pageNumber,
        IReadOnlyList<ScreenRect> lines, string quote, CancellationToken token)
    {
        var selection = lines.ToArray();
        if (selection.Length == 0 || selection.Any(line => line.IsEmpty || !double.IsFinite(line.Area)))
            throw new ArgumentException("无效的选文字行。", nameof(lines));
        var bounds = selection.Aggregate((a, b) => a.Union(b));
        return Task.Run(() => Capture(layout, pageNumber, bounds, AnnotationKind.Area, quote, token, selection), token);
    }

    private PageAnnotation Capture(DocumentLayout layout, int pageNumber, ScreenRect bounds,
        AnnotationKind kind, string quote, CancellationToken token, ScreenRect[]? lines = null)
    {
        var page = layout.Pages.FirstOrDefault(p => p.PageNumber == pageNumber)
            ?? throw new InvalidDataException("页码无效。");
        if (layout.Kind != DocumentKind.Pdf || page.Width <= 0 || page.Height <= 0 ||
            Math.Max(page.Width, page.Height) > 5600) throw new InvalidDataException("无法截取这一页。");
        var character = kind == AnnotationKind.Character;
        if (character)
        {
            token.ThrowIfCancellationRequested();
            var glyph = ReadLetter(layout.SourcePath, page, new ScreenPoint(bounds.CenterX, bounds.CenterY));
            if (glyph is null) throw new InvalidDataException("此处没有可识别的字符，请放大后点字或用框选。");
            (bounds, quote) = glyph.Value;
        }
        bounds = PageAnnotationPolicy.Clip(bounds, page.Width, page.Height);
        if (bounds.Width < 0.2 || bounds.Height < 0.2)
            throw new InvalidDataException("请在纸面上框出需要摘录的内容。");
        token.ThrowIfCancellationRequested();
        var scale = Math.Min(character ? 4 : 3, 3350 / Math.Max(page.Width, page.Height));
        var bitmap = renderer.RenderPage(layout.SourcePath, DocumentKind.Pdf, pageNumber, scale)
            ?? throw new InvalidDataException("无法读取 PDF 原页，请检查原件。");
        token.ThrowIfCancellationRequested();
        // 字形框可能停在基线，括号、积分下限和下标会伸出原框。框选则严格尊重手势边界。
        var padding = kind switch
        {
            AnnotationKind.Character => 1.5,
            AnnotationKind.Equation => Math.Clamp(bounds.Height * 0.32, 5, 9),
            AnnotationKind.Passage => 3,
            _ => 2
        };
        var crop = kind == AnnotationKind.Area ? bounds :
            PageAnnotationPolicy.Clip(bounds.Inflate(padding), page.Width, page.Height);
        if (lines != null)
        {
            lines = lines.Select(line => PageAnnotationPolicy.Clip(line, page.Width, page.Height))
                .Where(line => !line.IsEmpty).ToArray();
            if (lines.Length == 0) throw new InvalidDataException("选文在纸面之外。");
        }
        var image = Crop(bitmap, crop, page, lines);
        var label = character ? $"字符 {quote}" : PageAnnotation.Description(kind);
        return new PageAnnotation(Guid.NewGuid(), pageNumber, bounds, kind, label, quote, "", image)
        {
            TextLines = lines
        };
    }

    private static (ScreenRect, string)? ReadLetter(string path, DocumentPageInfo target, ScreenPoint point)
    {
        if (!target.HasTextLayer) return null;
        using var document = PdfDocument.Open(path);
        var page = document.GetPage(target.PageNumber);
        if (page.Rotation.Value % 360 != 0) return null;
        (ScreenRect, string)? best = null;
        var score = double.PositiveInfinity;
        foreach (var letter in page.Letters)
        {
            if (string.IsNullOrWhiteSpace(letter.Value) || letter.Value.Contains('�')) continue;
            var glyph = letter.GlyphRectangle;
            var rect = ScreenRect.FromBounds(Math.Min(glyph.Left, glyph.Right),
                page.Height - Math.Max(glyph.Top, glyph.Bottom), Math.Max(glyph.Left, glyph.Right),
                page.Height - Math.Min(glyph.Top, glyph.Bottom));
            if (rect.IsEmpty || !rect.Contains(new ScreenRect(point.X, point.Y, 0, 0), 1.15)) continue;
            var distance = Math.Pow(point.X - rect.CenterX, 2) + Math.Pow(point.Y - rect.CenterY, 2);
            if (distance >= score) continue;
            score = distance;
            best = (rect, letter.Value);
        }
        return best;
    }

    private static byte[] Crop(DocumentBitmap bitmap, ScreenRect rect, DocumentPageInfo page, ScreenRect[]? lines)
    {
        var x = bitmap.WidthPixels / page.Width;
        var y = bitmap.HeightPixels / page.Height;
        var left = Math.Clamp((int)Math.Floor(rect.Left * x), 0, bitmap.WidthPixels - 1);
        var top = Math.Clamp((int)Math.Floor(rect.Top * y), 0, bitmap.HeightPixels - 1);
        var width = Math.Clamp((int)Math.Ceiling(rect.Right * x) - left, 1, bitmap.WidthPixels - left);
        var height = Math.Clamp((int)Math.Ceiling(rect.Bottom * y) - top, 1, bitmap.HeightPixels - top);
        using var region = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        var address = region.GetPixels();
        // 选文保留字行的原有位置和行距，未选中的行首、行尾不进入图片。
        // 普通框选仍复制矩形内的每个像素。
        if (lines != null) region.Erase(SKColors.White);
        foreach (var line in lines ?? [rect])
        {
            var x0 = Math.Clamp((int)Math.Floor(line.Left * x), left, left + width);
            var y0 = Math.Clamp((int)Math.Floor(line.Top * y), top, top + height);
            var x1 = Math.Clamp((int)Math.Ceiling(line.Right * x), x0, left + width);
            var y1 = Math.Clamp((int)Math.Ceiling(line.Bottom * y), y0, top + height);
            if (x1 == x0) continue;
            for (var row = y0; row < y1; row++)
                Marshal.Copy(bitmap.Pixels, row * bitmap.Stride + x0 * 4,
                    address + (row - top) * region.RowBytes + (x0 - left) * 4, (x1 - x0) * 4);
        }
        using var bytes = region.Encode(SKEncodedImageFormat.Png, 100);
        return bytes.ToArray();
    }
}
