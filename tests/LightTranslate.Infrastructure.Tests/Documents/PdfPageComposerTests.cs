using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Documents.Pdf;
using UglyToad.PdfPig;

namespace LightTranslate.Infrastructure.Tests.Documents;

/// <summary>
/// 「原译交替页」导出的合成不变量：
/// 原文页只铺整页位图（无遮盖、无文字），译文页 = 页图 + 遮盖 + 文字层，
/// 两页都保持源页尺寸，且逐页按「原文页 → 译文页」交替。
///
/// 这里用 <see cref="DocumentBitmap"/> 直接构造合成计划，不依赖真实 PDF 渲染器；
/// 导出器页序用假 <see cref="IDocumentPageRenderer"/> / <see cref="IDocumentReader"/> 验证。
/// </summary>
public sealed class PdfPageComposerTests
{
    // ── 原文页：只铺整页位图 ────────────────────────────────────────────────

    [Fact]
    public void ComposeOriginalPage_PaintsWholeBitmapWithoutMasksOrText()
    {
        var bitmap = SolidBitmap(120, 160);

        var page = PdfPageComposer.ComposeOriginalPage(3, 612, 792, bitmap);

        Assert.Equal(3, page.PageNumber);
        Assert.Equal(612, page.PageWidthPoints);
        Assert.Equal(792, page.PageHeightPoints);
        Assert.Empty(page.Masks);
        Assert.Empty(page.TextRuns);
        var image = Assert.IsType<PdfImageSource>(page.Image);
        Assert.Equal(120, image.WidthPixels);
        Assert.Equal(160, image.HeightPixels);
        // 位图不复制像素：整页图像直接引用渲染结果的缓冲区。
        Assert.Same(bitmap.Pixels, image.Pixels);
        Assert.Equal(
            new PdfImagePlacement(0, 0, 612, 792),
            Assert.Single(page.ImagePlacements));
    }

    [Fact]
    public void ComposeOriginalPage_ContentStreamHasOneFullPageImageOnly()
    {
        var page = PdfPageComposer.ComposeOriginalPage(
            1,
            612,
            792,
            SolidBitmap(120, 160));

        var content = Encoding.Latin1.GetString(
            PdfPageComposer.EncodeContentStream(
                page.ToPlan(),
                new Dictionary<int, ushort>()));

        Assert.Contains("q 612 0 0 792 0 0 cm /Im0 Do", content, StringComparison.Ordinal);
        // 原文页绝不能带遮盖或文字：带了就是把还没翻译的原文再画一遍。
        Assert.DoesNotContain(" re f ", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Tj", content, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposeOriginalPage_NullBitmap_Throws() =>
        Assert.Throws<ArgumentNullException>(() =>
            PdfPageComposer.ComposeOriginalPage(
                1,
                612,
                792,
                (DocumentBitmap)null!));

    // ── 交替组合：原文页 + 译文页都保持原尺寸、共用同一图像实例 ──────────────

    [Fact]
    public void AlternatingPair_KeepsSourcePageSizeAndSharesOneImage()
    {
        var bitmap = SolidBitmap(120, 160);
        var image = PdfImageSource.FromBitmap(bitmap);
        var overlay = new DocumentPageOverlay(
            1,
            [new DocumentOverlayMask("p1-b1", new ScreenRect(72, 96, 300, 40))],
            [],
            []);
        var runs = new[] { new PdfTextRun("译文内容", 72, 96, 10.5, 300) };

        var original = PdfPageComposer.ComposeOriginalPage(1, 612, 792, image);
        var translated = PdfPageComposer.ComposeRasterPage(
            1,
            612,
            792,
            image,
            overlay,
            runs,
            DocumentExportContent.TranslationOnly);

        Assert.Equal(612, original.PageWidthPoints);
        Assert.Equal(612, translated.PageWidthPoints);
        Assert.Equal(792, original.PageHeightPoints);
        Assert.Equal(792, translated.PageHeightPoints);
        // 同一张源页图只建一个图像实例，写出器才能让两页复用同一个图像对象。
        Assert.Same(original.Image, translated.Image);
        Assert.Empty(original.Masks);
        Assert.Empty(original.TextRuns);
        Assert.Single(translated.Masks);
        Assert.Single(translated.TextRuns);
        Assert.Equal(
            new PdfImagePlacement(0, 0, 612, 792),
            Assert.Single(original.ImagePlacements));
        Assert.Equal(
            new PdfImagePlacement(0, 0, 612, 792),
            Assert.Single(translated.ImagePlacements));
    }

    [Fact]
    public void AlternatingPair_TranslatedPageCoversOriginalAndWritesTextLayer()
    {
        var overlay = new DocumentPageOverlay(
            1,
            [new DocumentOverlayMask("p1-b1", new ScreenRect(72, 96, 300, 40))],
            [],
            []);
        var runs = new[] { new PdfTextRun("译文", 72, 96, 10.5, 300) };

        var translated = PdfPageComposer.ComposeRasterPage(
            1,
            612,
            792,
            SolidBitmap(120, 160),
            overlay,
            runs,
            DocumentExportContent.TranslationOnly);

        var content = Encoding.Latin1.GetString(
            PdfPageComposer.EncodeContentStream(
                translated.ToPlan(),
                new Dictionary<int, ushort>()));

        Assert.Contains("q 612 0 0 792 0 0 cm /Im0 Do", content, StringComparison.Ordinal);
        Assert.Contains(" re f ", content, StringComparison.Ordinal);
        Assert.Contains("Tj", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// 现有 ComposeRasterPage 的左右并排行为必须原样保留：加宽页面、贴两次整页图。
    /// </summary>
    [Fact]
    public void ComposeRasterPage_Bilingual_StillSideBySide()
    {
        var page = PdfPageComposer.ComposeRasterPage(
            1,
            612,
            792,
            SolidBitmap(120, 160),
            new DocumentPageOverlay(1, [], [], []),
            [],
            DocumentExportContent.Bilingual);

        Assert.Equal((612 * 2) + 12, page.PageWidthPoints);
        Assert.Equal(792, page.PageHeightPoints);
        Assert.Equal(2, page.ImagePlacements.Count);
    }

    // ── 导出器：交替页模式逐页输出「原文页 → 译文页」 ────────────────────────

    [Fact]
    public async Task AlternatingPages_ExporterWritesOriginalThenTranslatedPerSourcePage()
    {
        using var workspace = new TemporaryWorkspace();
        var layout = BuildLayout(workspace.Path, pageCount: 2);
        var target = Path.Combine(workspace.Path, "paper.bilingual.pdf");
        var renderer = new FakePageRenderer(pageCount: 2);
        var exporter = CreateExporter(renderer);

        var result = await exporter.ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.Bilingual,
                target,
                DualLayout: DocumentDualLayout.AlternatingPages),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        // 每张源页只渲染一次，两页共用这次渲染的位图。
        Assert.Equal([1, 2], renderer.RequestedPages);

        var bytes = await File.ReadAllBytesAsync(target);
        using var document = PdfDocument.Open(bytes);
        Assert.Equal(4, document.NumberOfPages);
        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            var page = document.GetPage(number);
            Assert.Equal(612, page.Width, 1);
            Assert.Equal(792, page.Height, 1);
        }

        var contents = DecodeContentStreams(bytes);
        Assert.Equal(4, contents.Count);
        // 输出顺序固定为：源页1原文、源页1译文、源页2原文、源页2译文。
        AssertOriginalPageContent(contents[0]);
        AssertTranslatedPageContent(contents[1]);
        AssertOriginalPageContent(contents[2]);
        AssertTranslatedPageContent(contents[3]);
    }

    [Fact]
    public async Task SideBySide_ExporterStillWritesOneDoubledPagePerSourcePage()
    {
        using var workspace = new TemporaryWorkspace();
        var layout = BuildLayout(workspace.Path, pageCount: 2);
        var target = Path.Combine(workspace.Path, "paper.bilingual.pdf");
        var exporter = CreateExporter(new FakePageRenderer(pageCount: 2));

        var result = await exporter.ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.Bilingual,
                target),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        var bytes = await File.ReadAllBytesAsync(target);
        using var document = PdfDocument.Open(bytes);
        Assert.Equal(2, document.NumberOfPages);
        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            var page = document.GetPage(number);
            // 宽 = 原页宽 × 2 + 12pt 留白：与 1.8.0 的行为一致。
            Assert.Equal(1236, page.Width, 1);
            Assert.Equal(792, page.Height, 1);
        }
    }

    [Fact]
    public async Task TranslationOnly_ExporterIgnoresAlternatingLayout()
    {
        using var workspace = new TemporaryWorkspace();
        var layout = BuildLayout(workspace.Path, pageCount: 2);
        var target = Path.Combine(workspace.Path, "paper.zh.pdf");
        var exporter = CreateExporter(new FakePageRenderer(pageCount: 2));

        var result = await exporter.ExportAsync(
            new DocumentExportRequest(
                layout,
                DocumentExportFormat.Pdf,
                DocumentExportContent.TranslationOnly,
                target,
                DualLayout: DocumentDualLayout.AlternatingPages),
            CancellationToken.None);

        Assert.True(result.Succeeded, result.Message);
        var bytes = await File.ReadAllBytesAsync(target);
        using var document = PdfDocument.Open(bytes);
        Assert.Equal(2, document.NumberOfPages);
        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            var page = document.GetPage(number);
            Assert.Equal(612, page.Width, 1);
            Assert.Equal(792, page.Height, 1);
        }

        var contents = DecodeContentStreams(bytes);
        Assert.Equal(2, contents.Count);
        AssertTranslatedPageContent(contents[0]);
        AssertTranslatedPageContent(contents[1]);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static void AssertOriginalPageContent(string content)
    {
        Assert.Contains("/Im0 Do", content, StringComparison.Ordinal);
        Assert.DoesNotContain(" re f ", content, StringComparison.Ordinal);
        Assert.DoesNotContain("Tj", content, StringComparison.Ordinal);
    }

    private static void AssertTranslatedPageContent(string content)
    {
        Assert.Contains("/Im0 Do", content, StringComparison.Ordinal);
        Assert.Contains(" re f ", content, StringComparison.Ordinal);
        Assert.Contains("Tj", content, StringComparison.Ordinal);
    }

    /// <summary>字体只加载一次：写出器要给带文字层的页挂 /F1 资源，PdfPig 才肯解析内容流。</summary>
    private static readonly Lazy<TrueTypeFontLoadResult> SharedFont =
        new(PdfDocumentExporter.LoadDefaultFont);

    private static PdfDocumentExporter CreateExporter(FakePageRenderer renderer)
    {
        var font = SharedFont.Value;
        Assert.True(font.Font is not null, font.Message);
        return new(
            [new FakePdfReader()],
            renderer,
            () => font);
    }

    private static DocumentLayout BuildLayout(string directory, int pageCount)
    {
        var sourcePath = Path.Combine(directory, "source.pdf");
        File.WriteAllBytes(sourcePath, Encoding.ASCII.GetBytes("%PDF-1.7\n%%EOF\n"));

        var pages = new List<DocumentPageInfo>(pageCount);
        var blocks = new List<DocumentBlock>(pageCount);
        for (var number = 1; number <= pageCount; number++)
        {
            pages.Add(new DocumentPageInfo(number, new ScreenRect(0, 0, 612, 792)));
            blocks.Add(new DocumentBlock
            {
                Id = $"p{number}-b1",
                PageNumber = number,
                Rect = new ScreenRect(72, 96, 300, 40),
                Kind = DocumentBlockKind.Body,
                Text = $"第 {number} 页原文。",
                Style = new DocumentBlockStyle(10.5),
                ReadingOrder = number - 1,
                Translation = $"第 {number} 页译文。",
                Status = DocumentBlockStatus.Done
            });
        }

        return new DocumentLayout
        {
            Kind = DocumentKind.Pdf,
            Title = "原译交替页导出测试",
            SourcePath = sourcePath,
            Pages = pages,
            Blocks = blocks,
            BodyFontSize = 10.5
        };
    }

    private static DocumentBitmap SolidBitmap(int width, int height, byte seed = 0x40)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(seed + 0x10);
            pixels[i + 1] = (byte)(seed + 0x50);
            pixels[i + 2] = 0xC0;
            pixels[i + 3] = 0xFF;
        }

        return new DocumentBitmap(width, height, width * 4, pixels, Scale: 2.0);
    }

    /// <summary>
    /// 按页对象里的 <c>/Contents N 0 R</c> 顺序解出各页内容流——
    /// 字体文件、ToUnicode、CIDSet 也走 FlateDecode，不能按"非图像流"盲取。
    /// </summary>
    private static List<string> DecodeContentStreams(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var contentNumbers = Regex
            .Matches(text, @"/Contents (\d+) 0 R")
            .Select(match => int.Parse(
                match.Groups[1].Value,
                CultureInfo.InvariantCulture))
            .ToArray();
        Assert.NotEmpty(contentNumbers);

        var contents = new List<string>(contentNumbers.Length);
        foreach (var number in contentNumbers)
        {
            var objectHeader = $"\n{number} 0 obj\n";
            var objectStart = text.IndexOf(objectHeader, StringComparison.Ordinal);
            Assert.True(objectStart >= 0, $"找不到对象 {number} 的对象头。");
            var marker = text.IndexOf("\nstream\n", objectStart, StringComparison.Ordinal);
            Assert.True(marker > objectStart, $"对象 {number} 没有内容流。");

            var dictionary = text[(objectStart + objectHeader.Length)..marker];
            var lengthMatch = Regex.Match(dictionary, @"/Length (\d+)");
            Assert.True(lengthMatch.Success, $"对象 {number} 缺少 /Length。");
            var declared = int.Parse(
                lengthMatch.Groups[1].Value,
                CultureInfo.InvariantCulture);

            var dataStart = marker + "\nstream\n".Length;
            Assert.True(
                dataStart + declared <= bytes.Length,
                $"对象 {number} 的 /Length 超出了文件长度。");
            contents.Add(Encoding.Latin1.GetString(Inflate(bytes, dataStart, declared)));
        }

        return contents;
    }

    private static byte[] Inflate(byte[] bytes, int start, int length)
    {
        using var memory = new MemoryStream(bytes, start, length);
        using var zlib = new ZLibStream(memory, CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        zlib.CopyTo(decoded);
        return decoded.ToArray();
    }

    /// <summary>测试用假渲染器：按页号返回不同像素，并记录渲染顺序。</summary>
    private sealed class FakePageRenderer(int pageCount) : IDocumentPageRenderer
    {
        private readonly List<int> _requestedPages = [];

        public IReadOnlyList<int> RequestedPages => _requestedPages;

        public DocumentBitmap? RenderPage(
            string path,
            DocumentKind kind,
            int pageNumber,
            double scale)
        {
            _requestedPages.Add(pageNumber);
            return pageNumber >= 1 && pageNumber <= pageCount
                ? SolidBitmap(120, 160, (byte)(pageNumber * 20))
                : null;
        }
    }

    /// <summary>测试用假读取器：只声明能读 .pdf，永远不被导出路径调用。</summary>
    private sealed class FakePdfReader : IDocumentReader
    {
        public DocumentKind Kind => DocumentKind.Pdf;

        public bool CanRead(string path) =>
            string.Equals(
                Path.GetExtension(path),
                ".pdf",
                StringComparison.OrdinalIgnoreCase);

        public Task<DocumentSource> ReadAsync(
            string path,
            CancellationToken cancellationToken) =>
            Task.FromResult(DocumentSource.Failed("假读取器不参与导出。"));
    }

    private sealed class TemporaryWorkspace : IDisposable
    {
        public TemporaryWorkspace()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "lt-pdfcomposer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
                // 临时目录清理失败不影响测试结论。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }
}
