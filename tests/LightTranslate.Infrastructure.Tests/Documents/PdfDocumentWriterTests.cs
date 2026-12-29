using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Infrastructure.Documents.Pdf;
using UglyToad.PdfPig;

namespace LightTranslate.Infrastructure.Tests.Documents;

/// <summary>
/// PDF 写出器的结构不变量。
///
/// 这些断言直接对应两类真实故障，都是排查了几小时才定位到的：
/// ① 流的 <c>/Length</c> 与真实字节数不一致——消费端按错误长度切流，把
///    <c>endstream</c> 读进流里，症状却是 PdfPig 报 “No XObject with name /Im0”
///    与 PDFium 整页渲染全白，完全指不到长度字段；
/// ② 整页贴图矩阵写成像素数而不是页面点尺寸——1224×1584pt 的方块落在
///    612×792pt 页面之外，同样表现为“图不见了”。
/// 结构测试一律不依赖字体（<see cref="PdfDocumentWriter.Font"/> 传 null），
/// 只有文字层可选中性才需要系统中文字体。
/// </summary>
public sealed class PdfDocumentWriterTests
{
    // ── 流长度：/Length 必须精确指向 endstream ──────────────────────────────

    [Fact]
    public void TextOnlyPage_EveryStreamLengthPointsExactlyAtEndStream()
    {
        var bytes = WriteToBytes([TextPage("第一段译文。\n第二段译文。")]);

        var streams = ParseStreams(bytes);

        Assert.NotEmpty(streams);
        Assert.All(streams, stream => Assert.True(
            stream.EndsAtEndStream,
            $"第 {stream.Number} 个对象的 /Length={stream.DeclaredLength} " +
            $"没有落在 endstream 上，实际读到 [{stream.Tail}]"));
    }

    [Fact]
    public void ImageStream_LengthMatchesDecodedPixelCount()
    {
        var bytes = WriteToBytes([ImagePage(64, 64)]);

        var imageStream = ParseStreams(bytes).Single(stream =>
            stream.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal));
        var rgb = Decompress(bytes, imageStream);

        // /Length 写的必须正是这段 zlib 数据的字节数：写成像素数或差几个字节，
        // 消费端就会按错误长度切流（历史上正是这样丢掉整条图像流的）。
        Assert.Equal(64 * 64 * 3, rgb.Length);
    }

    [Fact]
    public void ImageStream_PixelPayloadRoundTripsThroughMatrix()
    {
        // 页面点数与像素数不同，确保矩阵取的是点
        var bytes = WriteToBytes([ImagePage(120, 160, 600, 800)]);

        var imageStream = ParseStreams(bytes).Single(stream =>
            stream.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal));
        var rgb = Decompress(bytes, imageStream);
        var content = DecodeContentStream(bytes);

        Assert.Equal(120 * 160 * 3, rgb.Length);
        Assert.Contains("/Im0 Do", content, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryFlateStream_IsRealZlibData()
    {
        var bytes = WriteToBytes([ImagePage(64, 64)]);

        var decompressed = ParseStreams(bytes)
            .Where(stream => stream.Dictionary.Contains(
                "/FlateDecode",
                StringComparison.Ordinal))
            .Select(stream => Decompress(bytes, stream))
            .ToArray();

        // /FlateDecode 要的是 RFC 1950（zlib，2 字节头 + Adler-32 尾）。
        // 曾经写成 DeflateStream 产出的裸 deflate，自研解码器“跳过前 2 字节”
        // 也能读出内容，看起来一切正常，真实消费端却整条流判失败。
        Assert.Equal(2, decompressed.Length);
        Assert.All(decompressed, payload => Assert.NotEmpty(payload));
    }
    // ── xref：偏移必须指向对象头 ────────────────────────────────────────────

    [Fact]
    public void XrefOffsets_PointAtObjectHeaders()
    {
        var bytes = WriteToBytes(
        [
            TextPage("甲"),
            TextPage("乙"),
            TextPage("丙")
        ]);

        var text = Encoding.Latin1.GetString(bytes);
        var startxref = text.LastIndexOf("startxref", StringComparison.Ordinal);
        Assert.True(startxref > 0, "缺少 startxref");
        var offset = int.Parse(
            text[(startxref + "startxref".Length)..].Trim().Split('\n')[0].Trim(),
            CultureInfo.InvariantCulture);
        Assert.Equal("xref", text.Substring(offset, 4));

        var lines = text[offset..].Split('\n');
        var count = int.Parse(lines[1].Trim().Split(' ')[1], CultureInfo.InvariantCulture);
        Assert.True(count >= 4, $"对象表太小：{count}");
        for (var number = 1; number < count; number++)
        {
            var entry = lines[2 + number];
            var objectOffset = int.Parse(entry[..10], CultureInfo.InvariantCulture);
            var expected = string.Format(
                CultureInfo.InvariantCulture,
                "{0} 0 obj",
                number);
            Assert.True(
                text.AsSpan(objectOffset).StartsWith(expected),
                $"xref 第 {number} 项指向 {objectOffset}，那里是 " +
                $"[{text.Substring(objectOffset, 20)}]");
        }
    }

    // ── 图像：矩阵用页面点、通道序 BGR→RGB ─────────────────────────────────

    [Fact]
    public void ImageMatrix_UsesPagePointsNotPixels()
    {
        // 位图像素数刻意与页面点数不同，才能区分"用了点"还是"用了像素"
        var bytes = WriteToBytes([ImagePage(1200, 1600, pageWidth: 600, pageHeight: 800)]);

        var content = DecodeContentStream(bytes);

        var match = Regex.Match(content, @"q (\S+) 0 0 (\S+) 0 0 cm /Im0 Do");
        Assert.True(match.Success, $"内容流里没有整页贴图指令：{content}");
        Assert.Equal(600, double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture));
        Assert.Equal(800, double.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// 双语档必须贴两次整页图：左半原页、右半译文页。曾经只贴一次且铺满
    /// 整个加宽画布，等于把原页横向拉伸一倍（宽高比 0.707 → 1.414），
    /// 左右两半各拿到被拉伸原页的一半，而"图还在、字也对"的表象掩盖了它。
    /// </summary>
    [Fact]
    public void BilingualPage_DrawsWholePageImageOncePerHalf()
    {
        const double pageWidth = 600;
        const double pageHeight = 800;
        var bytes = WriteToBytes(
            [ImagePage(1200, 1600, pageWidth, pageHeight, doubleSided: true)]);

        var content = DecodeContentStream(bytes);
        var placements = Regex.Matches(content, @"q (\S+) 0 0 (\S+) (\S+) 0 cm /Im0 Do");

        Assert.Equal(2, placements.Count);
        // 两次都必须按"原页点尺寸"贴，而不是按加宽后的画布
        Assert.All(placements, placement =>
        {
            Assert.Equal(
                pageWidth,
                double.Parse(placement.Groups[1].Value, CultureInfo.InvariantCulture));
            Assert.Equal(
                pageHeight,
                double.Parse(placement.Groups[2].Value, CultureInfo.InvariantCulture));
        });
        // 第一次在左半、第二次正好右移一个页宽 + 分隔
        Assert.Equal(
            0,
            double.Parse(placements[0].Groups[3].Value, CultureInfo.InvariantCulture));
        Assert.True(
            double.Parse(placements[1].Groups[3].Value, CultureInfo.InvariantCulture) > pageWidth,
            "第二次贴图没有右移，左右两半会重叠");
    }

    /// <summary>
    /// 每条流都必须以 <c>endstream</c> 收尾。图像流曾经走"内联对象体"那条路，
    /// 只补 <c>endobj</c> 而漏掉收尾关键字：PdfPig 与 PDFium 因为信任精确的
    /// /Length 而照常工作，预检工具与关键字扫描型解析器却会判不合规——
    /// 属于"两个消费端都测不出来"的隐性缺陷。
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryStreamObject_IsTerminatedByEndStream(bool withImage)
    {
        var bytes = WriteToBytes(withImage ? [ImagePage(32, 32)] : [TextPage("文字层")]);

        var streams = ParseStreams(bytes);

        Assert.NotEmpty(streams);
        Assert.All(streams, stream => Assert.True(
            stream.EndsAtEndStream,
            $"/Length={stream.DeclaredLength} 之后是 [{stream.Tail}]，缺少 endstream"));
        // 解析器只认 "\nstream\n" 关键字，条数也要对上：图像页正好是内容流 + 图像流，
        // 多一条就说明有流没有配对的收尾（少一条则是 /Length 把下一条流吃掉了）。
        Assert.Equal(withImage ? 2 : 1, streams.Count);
    }

    [Fact]
    public void ImageStream_ConvertsBgraToRgbChannelOrder()
    {
        // DocumentBitmap 的内存序是 B G R A（B=10 G=20 R=30 A=255），
        // /DeviceRGB 要按 R G B 逐个写，所以解出来必须是 30 20 10。
        var bitmap = new DocumentBitmap(
            1,
            1,
            4,
            [10, 20, 30, 255],
            1.0);
        var bytes = WriteToBytes([ImagePage(bitmap)]);

        var imageStream = ParseStreams(bytes).Single(stream =>
            stream.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal));
        var rgb = Decompress(bytes, imageStream);

        Assert.Equal(new byte[] { 30, 20, 10 }, rgb);
    }

    [Fact]
    public void ImageStream_CarriesDeviceRgbAndBitsPerComponent()
    {
        var bytes = WriteToBytes([ImagePage(8, 8)]);
        var text = Encoding.Latin1.GetString(bytes);

        Assert.Contains("/Subtype /Image", text, StringComparison.Ordinal);
        Assert.Contains("/ColorSpace /DeviceRGB", text, StringComparison.Ordinal);
        Assert.Contains("/BitsPerComponent 8", text, StringComparison.Ordinal);
        Assert.Contains("/Width 8", text, StringComparison.Ordinal);
        Assert.Contains("/Height 8", text, StringComparison.Ordinal);
    }

    // ── 多页位图：每页各自的图像 XObject ─────────────────────────────────────

    /// <summary>
    /// 两页不同位图必须各自建一个图像 XObject。历史缺陷是全篇只 AddImage 第一张
    /// 非空位图，所有带图页共用同一个 /Im0：单页测试全绿，双页 PDF 第 2 页起
    /// 显示的都是第 1 页的页图。
    /// </summary>
    [Fact]
    public void MultiPageImages_EachPageReferencesItsOwnImageObject()
    {
        // 1×1 纯色位图，内存序 B G R A；解出来是 /DeviceRGB 的 R G B。
        var first = new DocumentBitmap(1, 1, 4, [10, 20, 30, 255], 1.0);
        var second = new DocumentBitmap(1, 1, 4, [40, 50, 60, 255], 1.0);

        var bytes = WriteToBytes(
        [
            ImagePage(first, 600, 800, doubleSided: false),
            ImagePage(second, 600, 800, doubleSided: false)
        ]);

        var imageObjects = PageImageObjects(bytes);
        Assert.Equal(2, imageObjects.Count);
        Assert.NotEqual(imageObjects[0], imageObjects[1]);

        var streams = ParseStreams(bytes);
        Assert.Equal(
            new byte[] { 30, 20, 10 },
            Decompress(bytes, streams.Single(stream => stream.Number == imageObjects[0])));
        Assert.Equal(
            new byte[] { 60, 50, 40 },
            Decompress(bytes, streams.Single(stream => stream.Number == imageObjects[1])));

        // 两个内容流各贴一次自己的页图。
        Assert.Equal(2, Regex.Matches(DecodeContentStream(bytes), "/Im0 Do").Count);
    }

    /// <summary>
    /// 有图页 + 无图页混排：无图页不得带 /XObject 资源，全篇只生成一个图像对象。
    /// </summary>
    [Fact]
    public void MixedImageAndTextPages_OnlyImagePageCarriesXObject()
    {
        var bytes = WriteToBytes([ImagePage(8, 8), TextPage("只有文字的一页")]);

        var imageObject = Assert.Single(PageImageObjects(bytes));
        var imageStream = Assert.Single(ParseStreams(bytes).Where(stream =>
            stream.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal)));
        Assert.Equal(imageObject, imageStream.Number);

        // 只有带图页的内容流里有贴图指令；文字页仍然写出文字。
        var content = DecodeContentStream(bytes);
        Assert.Single(Regex.Matches(content, "/Im0 Do"));
        Assert.Contains("Tj", content, StringComparison.Ordinal);
    }

    /// <summary>
    /// 同一个 PdfImageSource 实例被多页复用（交替页档的原文页/译文页共用一张页图）
    /// 时只生成一个图像对象——否则同一张页图会被重复压缩，文件翻倍。
    /// </summary>
    [Fact]
    public void SharedImageSourceInstance_IsWrittenOnlyOnce()
    {
        var image = PdfImageSource.FromBitmap(
            new DocumentBitmap(1, 1, 4, [10, 20, 30, 255], 1.0));

        var bytes = WriteToBytes([ImagePageWith(image, 1), ImagePageWith(image, 2)]);

        var imageObjects = PageImageObjects(bytes);
        Assert.Equal(2, imageObjects.Count);
        Assert.Equal(imageObjects[0], imageObjects[1]);
        Assert.Single(ParseStreams(bytes).Where(stream =>
            stream.Dictionary.Contains("/Subtype /Image", StringComparison.Ordinal)));
    }

    /// <summary>
    /// 像素相同但不是同一个实例时**不**去重：去重按引用相等，避免把内容相等
    /// 误当成同一份位图（两者来源不同、生命周期也各自独立）。
    /// </summary>
    [Fact]
    public void DistinctImageInstancesWithSamePixels_AreNotShared()
    {
        var bitmap = new DocumentBitmap(1, 1, 4, [10, 20, 30, 255], 1.0);

        var bytes = WriteToBytes(
        [
            ImagePageWith(PdfImageSource.FromBitmap(bitmap), 1),
            ImagePageWith(PdfImageSource.FromBitmap(bitmap), 2)
        ]);

        var imageObjects = PageImageObjects(bytes);
        Assert.Equal(2, imageObjects.Count);
        Assert.NotEqual(imageObjects[0], imageObjects[1]);
    }

    // ── 页面几何：双语档宽度、仅译档尺寸 ───────────────────────────────────

    [Fact]
    public void BilingualPage_KeepsOriginalPageWidthForEachHalf()
    {
        var bytes = WriteToBytes([ImagePage(600, 800, 600, 800, doubleSided: true)]);

        using var document = PdfDocument.Open(bytes);
        var page = document.GetPage(1);

        // 宽 = 原页宽 × 2 + 留白；这里是结构断言，留白由生成器常量决定
        Assert.True(page.Width > 1200, $"双语页宽应大于 2×600，实际 {page.Width}");
        Assert.Equal(800, page.Height, 1);
    }

    [Fact]
    public void TranslationOnlyPage_UsesOriginalPageSize()
    {
        var bytes = WriteToBytes([ImagePage(600, 800)]);

        using var document = PdfDocument.Open(bytes);
        var page = document.GetPage(1);

        Assert.Equal(600, page.Width, 1);
        Assert.Equal(800, page.Height, 1);
    }

    // ── 文字层：Identity-H + ToUnicode 让中文可选中 ────────────────────────

    [Fact]
    public void ChineseTextLayer_IsSelectableAndSearchable()
    {
        var font = LoadChineseFontOrFail();
        const string source = "自研写出器的中文译文层。";
        var bytes = WriteToBytes([TextPage(source)], font);

        using var document = PdfDocument.Open(bytes);
        var page = document.GetPage(1);
        var extracted = string.Concat(page.Letters.Select(letter => letter.Value));

        Assert.True(page.Letters.Count > 0, "一个字符都取不到，文字层不可选中");
        Assert.Contains(source, extracted, StringComparison.Ordinal);
    }

    [Fact]
    public void TextUsesIdentityHHexGlyphIds()
    {
        var font = LoadChineseFontOrFail();
        var bytes = WriteToBytes([TextPage("中文")], font);

        var content = DecodeContentStream(bytes);

        // Identity-H：<hex glyph id> Tj，/F1 取自嵌入的 Type0 字体
        Assert.Contains("/F1", content, StringComparison.Ordinal);
        // .NET 的 Regex 没有 XDigit 这一类，十六进制字符类要自己写。
        Assert.Matches(@"<[0-9A-Fa-f]+> Tj", content);
        var text = Encoding.Latin1.GetString(bytes);
        Assert.Contains("/Encoding /Identity-H", text, StringComparison.Ordinal);
        Assert.Contains("/Subtype /CIDFontType2", text, StringComparison.Ordinal);
        Assert.Contains("/ToUnicode", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ChineseTitle_IsWrittenAsUtf16Be()
    {
        var bytes = WriteToBytes([TextPage("正文")], title: "中文标题");

        var text = Encoding.Latin1.GetString(bytes);

        // UTF-16BE + BOM，否则阅读器会按 PDFDocEncoding 解出乱码
        Assert.Contains("/Title <FEFF", text, StringComparison.Ordinal);
        Assert.Contains("4E2D", text, StringComparison.Ordinal); // 中
        Assert.Contains("6587", text, StringComparison.Ordinal); // 文
    }

    [Fact]
    public void FontFile_CarriesLength1()
    {
        var font = LoadChineseFontOrFail();
        var bytes = WriteToBytes([TextPage("中文")], font);

        var text = Encoding.Latin1.GetString(bytes);

        // 缺 /Length1 时多数消费端会认为 FontFile2 不可解析
        Assert.Contains("/FontFile2", text, StringComparison.Ordinal);
        Assert.Matches(@"/Length1 \d+", text);
    }

    // ── 辅助 ────────────────────────────────────────────────────────────────

    private static byte[] WriteToBytes(
        IReadOnlyList<PdfPageComposite> pages,
        TrueTypeFont? font = null,
        string title = "")
    {
        using var writer = new PdfDocumentWriter { Font = font, Title = title };
        writer.AddPages(pages);
        using var buffer = new MemoryStream();
        writer.Write(buffer);
        return buffer.ToArray();
    }

    private static PdfPageComposite TextPage(string text) =>
        new(1, 595, 842, null, [], [new PdfTextRun(text, 60, 80, 12, 475)]);

    private static PdfPageComposite ImagePage(int width, int height) =>
        ImagePage(width, height, width, height);

    private static PdfPageComposite ImagePage(
        int width,
        int height,
        double pageWidth,
        double pageHeight,
        bool doubleSided = false) =>
        ImagePage(
            new DocumentBitmap(width, height, width * 4, SolidBgra(width, height), 1.0),
            pageWidth,
            pageHeight,
            doubleSided);

    private static PdfPageComposite ImagePage(DocumentBitmap bitmap) =>
        ImagePage(bitmap, bitmap.WidthPixels, bitmap.HeightPixels, doubleSided: false);

    private static PdfPageComposite ImagePage(
        DocumentBitmap bitmap,
        double pageWidth,
        double pageHeight,
        bool doubleSided) =>
        PdfPageComposer.ComposeRasterPage(
            1,
            pageWidth,
            pageHeight,
            bitmap,
            new DocumentPageOverlay(1, [], [], []),
            [],
            doubleSided
                ? DocumentExportContent.Bilingual
                : DocumentExportContent.TranslationOnly);

    /// <summary>直接拿现成的 PdfImageSource 造一页（多页复用测试用，绕开合成器建实例）。</summary>
    private static PdfPageComposite ImagePageWith(
        PdfImageSource image,
        int pageNumber) =>
        new(pageNumber, 600, 800, image, [], [])
        {
            ImagePlacements = [new PdfImagePlacement(0, 0, 600, 800)]
        };

    /// <summary>按页序取出页资源里 /Im0 指向的图像对象号。</summary>
    private static List<int> PageImageObjects(byte[] bytes) =>
        [.. Regex
            .Matches(
                Encoding.Latin1.GetString(bytes),
                @"/XObject << /Im0 (\d+) 0 R >>")
            .Select(match => int.Parse(
                match.Groups[1].Value,
                CultureInfo.InvariantCulture))];

    private static byte[] SolidBgra(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0x40;
            pixels[i + 1] = 0x80;
            pixels[i + 2] = 0xC0;
            pixels[i + 3] = 0xFF;
        }

        return pixels;
    }

    private static TrueTypeFont LoadChineseFontOrFail()
    {
        var result = TrueTypeFont.LoadDefault();
        Assert.True(result.Font is not null, result.Message);
        return result.Font!;
    }

    private static byte[] Decompress(byte[] bytes, PdfStreamInfo stream)
    {
        using var memory = new MemoryStream(
            bytes,
            stream.DataStart,
            stream.DeclaredLength);
        using var zlib = new ZLibStream(memory, CompressionMode.Decompress);
        using var decoded = new MemoryStream();
        zlib.CopyTo(decoded);
        return decoded.ToArray();
    }

    private static string DecodeContentStream(byte[] bytes)
    {
        // 内容流是"非图像"的那些流；文字页没有图像，所以不能只挑含 /Im0 Do 的。
        return string.Concat(ParseStreams(bytes)
            .Where(stream => !stream.Dictionary.Contains(
                "/Subtype /Image",
                StringComparison.Ordinal))
            .Select(stream => Encoding.Latin1.GetString(Decompress(bytes, stream))));
    }

    /// <summary>
    /// 按 "N 0 obj … &gt;&gt;\nstream\n&lt;数据&gt;" 的顺序切出每条流，偏移全部按真实字节算。
    /// 只认行首的 <c>stream</c> 关键字——"endstream" 里也含 "stream" 子串，
    /// 用裸 IndexOf 会把收尾关键字也当成一条流。
    /// </summary>
    private static List<PdfStreamInfo> ParseStreams(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var streams = new List<PdfStreamInfo>();
        var search = 0;
        while (search < text.Length)
        {
            var marker = text.IndexOf("\nstream\n", search, StringComparison.Ordinal);
            if (marker < 0)
            {
                break;
            }

            var keyword = marker + 1;
            var dictionaryStart = text.LastIndexOf("<<", keyword, StringComparison.Ordinal);
            var lastEndObject = text.LastIndexOf("endobj", keyword, StringComparison.Ordinal);
            if (dictionaryStart < 0 || lastEndObject > dictionaryStart)
            {
                search = keyword + 6;
                continue;
            }

            var dictionary = text[dictionaryStart..keyword];
            var lengthMatch = Regex.Match(dictionary, @"/Length (\d+)");
            if (!lengthMatch.Success)
            {
                search = keyword + 6;
                continue;
            }

            var objectStart = text.LastIndexOf(" 0 obj\n", keyword, StringComparison.Ordinal);
            var numberStart = text.LastIndexOf('\n', Math.Max(0, objectStart)) + 1;
            var number = objectStart < 0
                ? 0
                : int.Parse(
                    text[numberStart..objectStart].Trim(),
                    CultureInfo.InvariantCulture);
            var declared = int.Parse(
                lengthMatch.Groups[1].Value,
                CultureInfo.InvariantCulture);
            var dataStart = keyword + "stream\n".Length;
            var after = dataStart + declared;
            var tail = after <= bytes.Length
                ? Encoding.Latin1.GetString(
                    bytes,
                    after,
                    Math.Min(24, bytes.Length - after)).TrimStart('\r', '\n')
                : string.Empty;
            streams.Add(new PdfStreamInfo(
                number,
                dictionary,
                dataStart,
                declared,
                tail.StartsWith("endstream", StringComparison.Ordinal),
                tail));
            search = Math.Clamp(after, keyword + 6, text.Length);
        }

        return streams;
    }

    private sealed record PdfStreamInfo(
        int Number,
        string Dictionary,
        int DataStart,
        int DeclaredLength,
        bool EndsAtEndStream,
        string Tail);
}
