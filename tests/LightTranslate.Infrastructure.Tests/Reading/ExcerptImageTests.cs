using System.IO;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class ExcerptImageTests
{
    private static readonly DocumentLayout Page = new() { Pages = [new(1, new(0, 0, 10, 12))] };
    private static readonly ScreenRect[] Lines = [new(4, 2, 4, 2), new(1, 5, 7, 2), new(1, 8, 3, 2)];

    private sealed class Pattern : IDocumentPageRenderer
    {
        public DocumentBitmap RenderPage(string path, DocumentKind kind, int pageNumber, double scale)
        {
            // 特意留出行尾填充，检查裁剪时确实按 stride 取像素。
            const int stride = 84;
            var bytes = new byte[stride * 24];
            for (var y = 0; y < 24; y++)
                for (var x = 0; x < 20; x++)
                {
                    var offset = y * stride + x * 4;
                    bytes[offset] = (byte)x;
                    bytes[offset + 1] = (byte)y;
                    bytes[offset + 2] = 140;
                    bytes[offset + 3] = 255;
                }
            return new(20, 24, stride, bytes, 2);
        }
    }

    [Fact]
    public async Task OnlySelectedLineSpansReachTheImageAndManualBoxesRetainEveryPixel()
    {
        var service = new PdfAnnotationService(new Pattern());
        var marked = await service.CaptureExcerptAsync(Page, 1, Lines, "three lines", default);
        var box = await service.CaptureAsync(Page, 1, marked.Bounds, AnnotationKind.Area, "box", default);
        Assert.Equal(new ScreenRect(1, 2, 7, 8), marked.Bounds);
        Assert.Equal(Lines, marked.TextLines);
        Assert.Null(box.TextLines);
        using var highlight = SKBitmap.Decode(marked.Image);
        using var rectangle = SKBitmap.Decode(box.Image);
        Assert.Equal((14, 16), (highlight.Width, highlight.Height));
        for (var y = 0; y < 16; y++)
            for (var x = 0; x < 14; x++)
            {
                var expected = new SKColor(140, (byte)(4 + y), (byte)(2 + x));
                Assert.Equal(expected, rectangle.GetPixel(x, y));
                var selected = y < 4 && x >= 6 || y is >= 6 and < 10 || y >= 12 && x < 6;
                Assert.Equal(selected ? expected : SKColors.White, highlight.GetPixel(x, y));
            }
    }

    [Fact]
    public async Task BothLegacyRectanglesAndNewLineSpansRoundTripInTheSameStudy()
    {
        var service = new PdfAnnotationService(new Pattern());
        var marked = await service.CaptureExcerptAsync(Page, 1, Lines, "excerpt", default);
        var old = await service.CaptureAsync(Page, 1, marked.Bounds, AnnotationKind.Area, "old", default);
        var study = ReadingSnapshot.FromText("Example", "Samples") with { Annotations = [old, marked] };
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ReadingFile.Extension);
        try
        {
            await ReadingFile.SaveAsync(path, study, default);
            var restored = await ReadingFile.LoadAsync(path, default);
            Assert.Null(restored.Annotations[0].TextLines);
            Assert.Equal(old.Image, restored.Annotations[0].Image);
            Assert.Equal(Lines, restored.Annotations[1].TextLines);
            Assert.Equal(marked.Image, restored.Annotations[1].Image);
            Assert.False(ReadingFile.IsValid(study with
            {
                Annotations = [marked with { TextLines = [new(400, 0, 22, 1)] }]
            }));
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
