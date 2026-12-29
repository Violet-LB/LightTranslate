using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Documents;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Writer;

namespace LightTranslate.Infrastructure.Tests.Documents;

/// <summary>
/// 矢量页导出（原文页/译文页都保持矢量内容，只在译文页追加遮盖与中文文字）。
/// 源 PDF 用 PdfPig 写出器现场生成，不依赖仓库里的 PDF 夹具，也不访问网络。
/// </summary>
public sealed class PdfVectorPageWriterTests : IDisposable
{
    private readonly string _directory;

    public PdfVectorPageWriterTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "lt-vector-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // 临时目录删不掉不影响断言。
        }
    }

    [Fact]
    public async Task AlternatingPages_WritesVectorOriginalThenTranslatedPage()
    {
        if (!VectorFontAvailable())
        {
            return;
        }

        var source = CreateSourcePdf();
        var layout = CreateLayout(source);
        var target = Path.Combine(_directory, "dual.pdf");

        var result = await CreateExporter().ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.Bilingual,
                target,
                1.0,
                DocumentDualLayout.AlternatingPages),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("矢量页", result.Message, StringComparison.Ordinal);
        Assert.True(new FileInfo(target).Length > 0);

        using var document = PdfDocument.Open(target);
        Assert.Equal(2, document.NumberOfPages);
        var original = document.GetPage(1);
        var translated = document.GetPage(2);
        Assert.Equal(612, original.Width, 1);
        Assert.Equal(612, translated.Width, 1);
        // 原文页是矢量复制：原文文字仍可选中。
        Assert.Contains("Layout preserving translation", original.Text, StringComparison.Ordinal);
        // 译文页：被翻译段的原文已从内容流删除，只剩中文（与图注/公式等未翻译内容）。
        Assert.Contains("已从内容流删除原文", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Layout preserving translation", translated.Text, StringComparison.Ordinal);
        Assert.Contains("按原文排版的中文译文", translated.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SideBySide_ComposesVectorWidePageWithBothLanguages()
    {
        if (!VectorFontAvailable())
        {
            return;
        }

        var source = CreateSourcePdf();
        var layout = CreateLayout(source);
        var target = Path.Combine(_directory, "dual-side-by-side.pdf");

        var result = await CreateExporter().ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.Bilingual,
                target,
                1.0,
                DocumentDualLayout.SideBySide),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("左右并排", result.Message, StringComparison.Ordinal);
        using var document = PdfDocument.Open(target);
        Assert.Equal(1, document.NumberOfPages);
        var page = document.GetPage(1);
        Assert.Equal(1224, page.Width, 1);
        Assert.Equal(792, page.Height, 1);
        Assert.Contains("按原文排版的中文译文", page.Text, StringComparison.Ordinal);
        Assert.Contains("Layout preserving translation", page.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TranslationOnly_WritesSingleVectorTranslatedPage()
    {
        if (!VectorFontAvailable())
        {
            return;
        }

        var source = CreateSourcePdf();
        var layout = CreateLayout(source);
        var target = Path.Combine(_directory, "mono.pdf");

        var result = await CreateExporter().ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.TranslationOnly,
                target),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        using var document = PdfDocument.Open(target);
        Assert.Equal(1, document.NumberOfPages);
        var translated = document.GetPage(1);
        Assert.DoesNotContain("Layout preserving translation", translated.Text, StringComparison.Ordinal);
        Assert.Contains("按原文排版的中文译文", translated.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingSourceFile_FallsBackToReflowWithoutFailing()
    {
        var layout = CreateLayout(Path.Combine(_directory, "missing.pdf"));
        var target = Path.Combine(_directory, "reflow.pdf");

        var result = await CreateExporter().ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.TranslationOnly,
                target),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        using var document = PdfDocument.Open(target);
        Assert.Equal(1, document.NumberOfPages);
        Assert.Contains("按原文排版的中文译文", document.GetPage(1).Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1.75)]
    [InlineData(3.35)]
    public async Task ReaderBitmapIsFrozenAndMatchesTheRawPage(double scale)
    {
        var path = CreateSourcePdf();
        var renderer = new PdfPageRenderer();
        var raw = renderer.RenderPage(path, DocumentKind.Pdf, 1, scale);
        Assert.NotNull(raw);
        var shown = await Task.Run(() => renderer.RenderForReading(path, 1, scale, default));
        Assert.NotNull(shown);
        Assert.True(shown.IsFrozen);
        Assert.Equal(raw.WidthPixels, shown.PixelWidth);
        Assert.Equal(raw.HeightPixels, shown.PixelHeight);
        var pixels = new byte[raw.Pixels.Length];
        shown.CopyPixels(pixels, raw.Stride, 0);
        Assert.True(pixels.AsSpan().SequenceEqual(raw.Pixels));
        Assert.Same(raw, renderer.RenderPage(path, DocumentKind.Pdf, 1, scale));
    }

    [Fact]
    public void ReaderRejectsInvalidOrCancelledPageRequests()
    {
        var path = CreateSourcePdf();
        var renderer = new PdfPageRenderer();
        Assert.Null(renderer.RenderForReading(path, 0, 1.5, default));
        Assert.Null(renderer.RenderForReading(path, 2, 1.5, default));
        Assert.Null(renderer.RenderForReading(Path.Combine(_directory, "missing.pdf"), 1, 1.5, default));
        Assert.Throws<OperationCanceledException>(() =>
            renderer.RenderForReading(path, 1, 1.5, new CancellationToken(true)));
    }

    private static bool VectorFontAvailable() =>
        File.Exists(@"C:\Windows\Fonts\Deng.ttf") ||
        File.Exists(@"C:\Windows\Fonts\simkai.ttf") ||
        File.Exists(@"C:\Windows\Fonts\simfang.ttf");

    private static PdfDocumentExporter CreateExporter() =>
        new([], new PdfPageRenderer());

    private string CreateSourcePdf()
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(612, 792);
        page.AddText(
            "Layout preserving translation",
            14,
            new PdfPoint(72, 700),
            font);
        page.AddText(
            "The translated page keeps the original layout.",
            11,
            new PdfPoint(72, 660),
            font);
        var path = Path.Combine(_directory, "source.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private static DocumentLayout CreateLayout(string sourcePath) =>
        new()
        {
            Kind = DocumentKind.Pdf,
            Title = "vector-test",
            SourcePath = sourcePath,
            Pages = [new DocumentPageInfo(1, new ScreenRect(0, 0, 612, 792))],
            BodyFontSize = 11,
            Blocks =
            [
                new DocumentBlock
                {
                    Id = "p1-b0",
                    PageNumber = 1,
                    Rect = ScreenRect.FromBounds(72, 78, 500, 94),
                    Kind = DocumentBlockKind.Body,
                    Text = "Layout preserving translation",
                    Style = new DocumentBlockStyle(14),
                    ReadingOrder = 0,
                    Status = DocumentBlockStatus.Done,
                    Translation = "按原文排版的中文译文"
                }
            ]
        };
}
