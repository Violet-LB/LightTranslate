using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace LightTranslate.Infrastructure.Documents.Pdf;

/// <summary>
/// 自研 PDF 写出器（PDF 1.7，不引入 PDFsharp / iText / QuestPDF / Docnet.Core）。
///
/// 结构：
/// <code>
/// Catalog → Pages → Page → Contents
///                       ↘ XObject(Image, /DeviceRGB + /FlateDecode)   ← 每页一张（引用相等的实例复用）
///                       ↘ Font(Type0 / Identity-H → CIDFontType2 → FontDescriptor
///                                                              → FontFile2 + CIDSet + ToUnicode)
/// </code>
/// 两个必须自己守住的细节：
/// ① xref 表偏移必须精确到字节——正文边写边记偏移，最后补表；
/// ② 内容流里的字形号必须与 FontFile2 的子集顺序一致——所以流程是
///    "先收集码点 → 子集化 → 再编码内容流"，绝不边写边编码。
/// 超过 <see cref="InMemoryStreamLimit"/> 的流对象走临时文件，整篇 PDF 不常驻内存。
/// </summary>
public sealed class PdfDocumentWriter : IDisposable
{
    /// <summary>超过这个大小的流对象改存临时文件。</summary>
    public const int InMemoryStreamLimit = 2 * 1024 * 1024;

    private const int CopyBufferSize = 1 << 16;

    /// <summary>位图按行分块编码，单批最多堆叠这么多原始 RGB 字节。</summary>
    private const int ImageChunkBytes = 1 << 22;

    private readonly List<PdfObjectEntry> _objects = [];
    private readonly List<int> _pageObjectNumbers = [];
    private readonly List<PdfPageComposite> _pages = [];
    private readonly FileStream _tempStream;
    private readonly string _tempPath;

    private int _fontObjectNumber = -1;
    private bool _finalized;

    public PdfDocumentWriter(string? temporaryDirectory = null)
    {
        _tempPath = Path.Combine(
            temporaryDirectory ?? Path.GetTempPath(),
            $"lt-pdf-{Guid.NewGuid():N}.tmp");
        _tempStream = new FileStream(
            _tempPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            CopyBufferSize,
            FileOptions.DeleteOnClose);
        CatalogObjectNumber = AddPlaceholder();
        PagesObjectNumber = AddPlaceholder();
    }

    public int CatalogObjectNumber { get; }

    public int PagesObjectNumber { get; }

    /// <summary>已加入的页数（写出前后都是同一个数）。</summary>
    public int PageCount => _pages.Count;

    public string Title { get; init; } = string.Empty;

    public string Creator { get; init; } = "轻译 LightTranslate";

    /// <summary>嵌入的中文字体；null 表示无法嵌入（写出仍继续，文字层为空）。</summary>
    public TrueTypeFont? Font { get; init; }

    /// <summary>字体降级说明，直接进 <c>DocumentExportResult.Message</c>。</summary>
    public string FontMessage { get; init; } = string.Empty;

    /// <summary>字体缺少字形的字符（已完成编码，但画出来是空缺的）。</summary>
    public IReadOnlyList<char> MissingCharacters { get; private set; } = [];

    public void Dispose()
    {
        _tempStream.Dispose();
        if (File.Exists(_tempPath))
        {
            try
            {
                File.Delete(_tempPath);
            }
            catch (IOException)
            {
                // 临时文件删不掉不影响导出结果。
            }
        }
    }

    /// <summary>加入一页（位图打底 + 遮盖 + 文字）。</summary>
    public void AddPage(PdfPageComposite page)
    {
        ArgumentNullException.ThrowIfNull(page);
        ObjectDisposedException.ThrowIf(_finalized, this);
        _pages.Add(page);
    }

    /// <summary>批量加入页面（重排路径一次给你一串）。</summary>
    public void AddPages(IEnumerable<PdfPageComposite> pages)
    {
        foreach (var page in pages)
        {
            AddPage(page);
        }
    }

    /// <summary>清空已加入的页面：位图路径失败要改走重排时用。</summary>
    public void ResetPages()
    {
        ObjectDisposedException.ThrowIf(_finalized, this);
        _pages.Clear();
    }

    /// <summary>当前已加入的页面（写出后才分配对象号）。</summary>
    public IReadOnlyList<PdfPagePlan> Plans
    {
        get
        {
            var plans = new List<PdfPagePlan>(_pages.Count);
            foreach (var page in _pages)
            {
                plans.Add(page.ToPlan());
            }

            return plans;
        }
    }

    /// <summary>
    /// 把整篇文档写入 <paramref name="output"/>。调用方负责"临时文件 + 改名"，
    /// 这里只负责字节。
    /// </summary>
    public void Write(Stream output)
    {
        ArgumentNullException.ThrowIfNull(output);
        ObjectDisposedException.ThrowIf(_finalized, this);
        if (_pages.Count == 0)
        {
            throw new InvalidOperationException("PDF 至少要有一页。");
        }

        var pages = Plans;
        _finalized = true;
        var codePoints = PdfPageComposer.CollectCodePoints(pages);
        var encodedGlyphs = BuildGlyphMap(codePoints, out var subset);
        var contentNumbers = new List<int>(pages.Count);
        foreach (var page in pages)
        {
            contentNumbers.Add(AddStream(
                Compress(PdfPageComposer.EncodeContentStream(page, encodedGlyphs)),
                "/Filter /FlateDecode"));
        }

        // 每页的位图各自建一个图像 XObject。曾经全篇只 AddImage 第一张非空位图、
        // 所有带图页共用同一个 /Im0：多页 PDF 从第 2 页起显示的都是第 1 页的页图，
        // 单页测试完全测不出来。相同 PdfImageSource **实例**（引用相等，例如交替页档
        // 的原文页与译文页共用同一张页图）按引用去重，避免同一张图重复压缩、文件翻倍。
        var imageNumbers = new Dictionary<PdfImageSource, int>(
            ReferenceEqualityComparer.Instance);
        foreach (var page in pages)
        {
            if (page.Image is { } pageImage &&
                pageImage.WidthPixels > 0 &&
                pageImage.HeightPixels > 0 &&
                !imageNumbers.ContainsKey(pageImage))
            {
                imageNumbers[pageImage] = AddImage(pageImage);
            }
            foreach (var snippet in page.InlineImages)
                if (!imageNumbers.ContainsKey(snippet.Image)) imageNumbers[snippet.Image] = AddImage(snippet.Image);
        }

        if (subset is not null)
        {
            _fontObjectNumber = AddFont(subset, Font!);
        }

        var pageNumbers = new List<int>(pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            // 页资源里的 /Im0 指向**本页**的图像对象；内容流仍统一用 /Im0 名称，
            // 因为资源字典是按页区分的。
            var resources = page.Image is { } image &&
                imageNumbers.TryGetValue(image, out var imageNumber)
                ? $"/Im0 {imageNumber} 0 R "
                : string.Empty;
            for (var n = 0; n < page.InlineImages.Count; n++)
                resources += $"/Note{n} {imageNumbers[page.InlineImages[n].Image]} 0 R ";
            if (resources.Length > 0) resources = "/XObject << " + resources + ">> ";
            var fontResource = _fontObjectNumber >= 0 && page.TextRuns.Count > 0
                ? $"/Font << /F1 {_fontObjectNumber} 0 R >> "
                : string.Empty;
            var body = string.Format(
                CultureInfo.InvariantCulture,
                "<< /Type /Page /Parent {0} 0 R /MediaBox [0 0 {1} {2}] "
                + "/Resources << {3}{4}>> /Contents {5} 0 R /Lang (zh-CN) >>",
                PagesObjectNumber,
                PdfPageComposer.F(page.PageWidthPoints),
                PdfPageComposer.F(page.PageHeightPoints),
                resources,
                fontResource,
                contentNumbers[i]);
            pageNumbers.Add(AddInline(Encoding.ASCII.GetBytes(body)));
        }

        _pageObjectNumbers.Clear();
        _pageObjectNumbers.AddRange(pageNumbers);
        SetInline(
            PagesObjectNumber,
            Encoding.ASCII.GetBytes(BuildPagesBody(pageNumbers)));
        SetInline(
            CatalogObjectNumber,
            Encoding.ASCII.GetBytes(
                $"<< /Type /Catalog /Pages {PagesObjectNumber} 0 R "
                + "/PageLayout /SinglePage /ViewerPreferences "
                + "<< /DisplayDocTitle true >> >>"));

        var infoNumber = AddInline(Encoding.ASCII.GetBytes(
            $"<< /Title {PdfStrings.TextString(Title)} "
            + $"/Creator {PdfStrings.TextString(Creator)} "
            + $"/Producer {PdfStrings.TextString("轻译 LightTranslate 自研 PDF 写出器")} >>"));

        Emit(output, infoNumber);
    }

    /// <summary>用嵌入字体测量文本宽度；没有字体时按"每字一个字号宽"估算。</summary>
    public double MeasureText(string text, double fontSize) =>
        string.IsNullOrEmpty(text) || fontSize <= 0
            ? 0
            : Font is null
                ? text.Length * fontSize
                : Font.MeasureWidth(text, fontSize);

    /// <summary>按宽度折行；没有字体时退化成等宽折行。</summary>
    public IReadOnlyList<string> WrapText(
        string text,
        double fontSize,
        double maxWidth)
    {
        if (Font is not null)
        {
            return Font.WrapText(text, fontSize, maxWidth);
        }

        var lines = new List<string>();
        foreach (var paragraph in Normalize(text).Split('\n'))
        {
            var trimmed = paragraph.Trim();
            if (trimmed.Length == 0)
            {
                continue;
            }

            var perLine = maxWidth <= 0
                ? trimmed.Length
                : Math.Max(1, (int)(maxWidth / fontSize));
            for (var offset = 0; offset < trimmed.Length; offset += perLine)
            {
                lines.Add(trimmed.Substring(
                    offset,
                    Math.Min(perLine, trimmed.Length - offset)));
            }
        }

        return lines;
    }

    internal static string Normalize(string text) =>
        (text ?? string.Empty)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');

    private Dictionary<int, ushort> BuildGlyphMap(
        IReadOnlyCollection<int> codePoints,
        out TrueTypeFont.TrueTypeSubset? subset)
    {
        var map = new Dictionary<int, ushort>(codePoints.Count);
        subset = null;
        var font = Font;
        if (font is null)
        {
            MissingCharacters = [.. codePoints.Select(ToChar)];
            return map;
        }

        var missing = new List<char>();
        var originalGlyphs = new List<ushort>(codePoints.Count);
        var perCodePoint = new Dictionary<int, ushort>(codePoints.Count);
        foreach (var codePoint in codePoints)
        {
            var glyphId = font.GlyphId((uint)codePoint);
            if (glyphId == 0)
            {
                missing.Add(ToChar(codePoint));
                continue;
            }

            perCodePoint[codePoint] = glyphId;
            originalGlyphs.Add(glyphId);
        }

        MissingCharacters = missing;
        subset = font.BuildSubset(originalGlyphs);
        var widths = new Dictionary<int, int>(subset.OriginalGlyphIds.Count);
        for (var i = 0; i < subset.OriginalGlyphIds.Count; i++)
        {
            widths[i] = (int)Math.Round(
                font.AdvanceWidth(subset.OriginalGlyphIds[i]));
        }

        subset = subset with { AdvanceWidths = widths };
        foreach (var pair in perCodePoint)
        {
            map[pair.Key] = pair.Value < subset.GlyphIdMap.Length
                ? subset.GlyphIdMap[pair.Value]
                : pair.Value;
        }

        return map;
    }

    private static char ToChar(int codePoint) =>
        codePoint is > 0 and <= 0xFFFF ? (char)codePoint : '?';

    private string BuildPagesBody(IReadOnlyList<int> pageNumbers)
    {
        var builder = new StringBuilder();
        builder.Append("<< /Type /Pages /Count ")
            .Append(pageNumbers.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" /Kids [");
        foreach (var number in pageNumbers)
        {
            builder.Append(number.ToString(CultureInfo.InvariantCulture))
                .Append(" 0 R ");
        }

        return builder.Append("] >>").ToString();
    }

    private int AddFont(TrueTypeFont.TrueTypeSubset subset, TrueTypeFont font)
    {
        // /Length1 = 解压后的字体字节数。缺了它，多数消费端（含 PdfPig）会认为
        // FontFile2 不可解析，于是整页一个字符都取不到——排查起来非常费劲。
        var fontFileName = AddStream(
            Compress(subset.FontFile),
            $"/Filter /FlateDecode /Length1 {subset.FontFile.Length}");
        var toUnicodeName = AddStream(
            Compress(Encoding.ASCII.GetBytes(BuildToUnicodeCMap(subset.ToUnicode))),
            "/Filter /FlateDecode");
        var cidSetName = AddStream(
            Compress(BuildCidSet(subset.OriginalGlyphIds.Count)),
            "/Filter /FlateDecode");
        var descriptorName = AddInline(Encoding.ASCII.GetBytes(
            $"<< /Type /FontDescriptor /FontName /LTDoc "
            + $"/Flags {(font.Italic ? 64 : 0) | 32} "
            + $"/FontBBox [{font.XMin} {font.YMin} {font.XMax} {font.YMax}] "
            + $"/ItalicAngle {(font.Italic ? -12 : 0)} /Ascent {font.YMax} "
            + $"/Descent {font.YMin} "
            + $"/CapHeight {Math.Max(1, font.YMax * 7 / 10)} /StemV 80 "
            + $"/FontFile2 {fontFileName} 0 R /CIDSet {cidSetName} 0 R >>"));

        var cidName = AddInline(Encoding.ASCII.GetBytes(
            "<< /Type /Font /Subtype /CIDFontType2 /BaseFont /LTDoc "
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) "
            + "/Supplement 0 >> "
            + $"/FontDescriptor {descriptorName} 0 R /DW 1000 "
            + $"/W {BuildWidthArray(subset)} /CIDToGIDMap /Identity >>"));

        return AddInline(Encoding.ASCII.GetBytes(
            "<< /Type /Font /Subtype /Type0 /BaseFont /LTDoc "
            + "/Encoding /Identity-H "
            + $"/DescendantFonts [{cidName} 0 R] "
            + $"/ToUnicode {toUnicodeName} 0 R >>"));
    }

    /// <summary>子集含有的 CID 位图（PDF/A 要求，其它阅读器忽略）。</summary>
    private static byte[] BuildCidSet(int glyphCount)
    {
        var bytes = new byte[Math.Max(1, (glyphCount + 7) / 8)];
        for (var i = 0; i < glyphCount; i++)
        {
            bytes[i / 8] |= (byte)(0x80 >> (i % 8));
        }

        return bytes;
    }

    /// <summary>
    /// <c>/W</c> 数组：<c>[0 [w0 w1 …]]</c>，下标是子集字形号，宽度单位 1/1000 em。
    /// 一律显式写出（中文标点宽度与拉丁字母不同，省略会错位）。
    /// </summary>
    private static string BuildWidthArray(TrueTypeFont.TrueTypeSubset subset)
    {
        var builder = new StringBuilder("[0 [");
        for (var i = 0; i < subset.OriginalGlyphIds.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(' ');
            }

            builder.Append(subset.AdvanceWidths.TryGetValue(i, out var width)
                ? width.ToString(CultureInfo.InvariantCulture)
                : "1000");
        }

        return builder.Append("]]").ToString();
    }

    private static string BuildToUnicodeCMap(
        IReadOnlyDictionary<ushort, int> toUnicode)
    {
        var builder = new StringBuilder();
        builder.Append(
            "/CIDInit /ProcSet findresource begin\n"
            + "12 dict begin\n"
            + "begincmap\n"
            + "/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) "
            + "/Supplement 0 >> def\n"
            + "/CMapName /Adobe-Identity-UCS def\n"
            + "/CMapType 2 def\n"
            + "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n");

        var entries = toUnicode
            .Where(pair => pair.Key != 0 && pair.Value > 0)
            .OrderBy(pair => pair.Key)
            .ToArray();

        // 连续区段用 bfrange，零散字符用 bfchar；每批最多 100 条（规范上限）。
        var ranges = new List<(ushort Start, ushort End, int Code)>();
        var index = 0;
        while (index < entries.Length)
        {
            var start = entries[index].Key;
            var code = entries[index].Value;
            var end = start;
            while (index + 1 < entries.Length &&
                   entries[index + 1].Key == end + 1 &&
                   entries[index + 1].Value == entries[index].Value + 1)
            {
                index++;
                end = entries[index].Key;
            }

            ranges.Add((start, end, code));
            index++;
        }

        foreach (var batch in Chunk(
                     ranges.Where(range => range.Start == range.End).ToArray(),
                     100))
        {
            builder.Append(batch.Count.ToString(CultureInfo.InvariantCulture))
                .Append(" beginbfchar\n");
            foreach (var range in batch)
            {
                builder.Append('<')
                    .Append(range.Start.ToString("X4", CultureInfo.InvariantCulture))
                    .Append("> <")
                    .Append(ToUtf16Hex(range.Code))
                    .Append(">\n");
            }

            builder.Append("endbfchar\n");
        }

        foreach (var batch in Chunk(
                     ranges.Where(range => range.Start != range.End).ToArray(),
                     100))
        {
            builder.Append(batch.Count.ToString(CultureInfo.InvariantCulture))
                .Append(" beginbfrange\n");
            foreach (var range in batch)
            {
                builder.Append('<')
                    .Append(range.Start.ToString("X4", CultureInfo.InvariantCulture))
                    .Append("> <")
                    .Append(range.End.ToString("X4", CultureInfo.InvariantCulture))
                    .Append("> <")
                    .Append(ToUtf16Hex(range.Code))
                    .Append(">\n");
            }

            builder.Append("endbfrange\n");
        }

        return builder.Append(
            "endcmap\n"
            + "CMapName currentdict /CMap defineresource pop\n"
            + "end\nend\n").ToString();
    }

    private static IEnumerable<List<T>> Chunk<T>(
        IReadOnlyList<T> source,
        int size)
    {
        for (var offset = 0; offset < source.Count; offset += size)
        {
            var count = Math.Min(size, source.Count - offset);
            var batch = new List<T>(count);
            for (var i = offset; i < offset + count; i++)
            {
                batch.Add(source[i]);
            }

            yield return batch;
        }
    }

    private static string ToUtf16Hex(int codePoint) =>
        codePoint <= 0xFFFF
            ? ((ushort)codePoint).ToString("X4", CultureInfo.InvariantCulture)
            : string.Concat(
                char.ConvertFromUtf32(codePoint).Select(value =>
                    ((ushort)value).ToString("X4", CultureInfo.InvariantCulture)));

    /// <summary>
    /// 位图 XObject：BGRA32 转 /DeviceRGB 后按 zlib 压缩，作为**完整对象体**交给
    /// <see cref="Emit"/>（与 <see cref="AddStream"/> 同一条路径）。
    ///
    /// 这里刻意不做"先占位、后回填 /Length"：那条路已经出过两次真实故障——
    /// 回填位置算错会让 /Length 少 4 字节，消费端于是按错误的长度切流，
    /// 把后面的 "endstream" 读进流里，症状却是
    /// "No XObject with name /Im0 found on page 1"（PdfPig）
    /// 与"整页渲染全白"（PDFium），完全指不到长度字段。
    /// 图像流先压缩到内存再拼对象体，长度一次写对，问题从根上不存在。
    /// </summary>
    private int AddImage(PdfImageSource image)
    {
        var number = AddPlaceholder();
        byte[] compressed;
        using (var buffer = new MemoryStream(
            Math.Max(1024, image.WidthPixels * image.HeightPixels / 4)))
        {
            WriteRgbDeflate(image, buffer);
            compressed = buffer.ToArray();
        }

        var header = string.Format(
            CultureInfo.InvariantCulture,
            "<< /Type /XObject /Subtype /Image /Width {0} /Height {1} "
            + "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode "
            + "/Length {2} >>\nstream\n",
            image.WidthPixels,
            image.HeightPixels,
            compressed.Length);
        var prefix = Encoding.ASCII.GetBytes(header);
        // 数据之后必须是 "\nendstream"：PDF 规范要求流以 endstream 收尾，
        // 而"只看 /Length 不看关键字"的解析器（PdfPig、PDFium 都这样）能容忍缺失，
        // 但预检工具、PDF/A 校验器与关键字扫描型解析器会判不合规。
        // "/Length" 只覆盖压缩数据本身，收尾换行与关键字不计入。
        var suffix = EndStream;
        var body = new byte[prefix.Length + compressed.Length + suffix.Length];
        prefix.CopyTo(body, 0);
        compressed.CopyTo(body, prefix.Length);
        suffix.CopyTo(body, prefix.Length + compressed.Length);
        SetInline(number, body);
        return number;
    }

    private static void WriteRgbDeflate(PdfImageSource image, Stream target)
    {
        // 同 Compress：位图流也必须带 zlib 头尾（RFC 1950），不能是裸 deflate。
        using var deflate = new ZLibStream(
            target,
            CompressionLevel.Fastest,
            leaveOpen: true);
        var rowBytes = image.RowBytes;
        var rowsPerChunk = Math.Max(
            1,
            ImageChunkBytes / Math.Max(1, image.WidthPixels * 3));
        var buffer = new byte[image.WidthPixels * 3 * rowsPerChunk];
        var row = 0;
        var pixels = image.Pixels;
        while (row < image.HeightPixels)
        {
            var rows = Math.Min(rowsPerChunk, image.HeightPixels - row);
            var length = rows * image.WidthPixels * 3;
            for (var r = 0; r < rows; r++)
            {
                var source = (row + r) * rowBytes;
                var destination = r * image.WidthPixels * 3;
                for (var x = 0; x < image.WidthPixels; x++)
                {
                    // DocumentBitmap 是 BGRA32，PDF 的 /DeviceRGB 每个像素按 R、G、B 排列，
                    // 所以必须把 R(源第 2 字节) 放到输出第 1 位、B(源第 0 字节) 放到第 3 位。
                    // 曾经按 B→1、G→2、R→3 原样搬运，等于 R/B 互换：arXiv 这类近乎灰度的
                    // 页面目检看不出来，一旦页里有彩色插图（红蓝尤其明显）就会整体偏色。
                    // channelprobe 用"纯红位图→渲染回来仍是红"这条端到端断言盯住它。
                    var pixel = source + (x * 4);
                    buffer[destination] = pixel + 2 < pixels.Length
                        ? pixels[pixel + 2]
                        : (byte)255;
                    buffer[destination + 1] = pixel + 1 < pixels.Length
                        ? pixels[pixel + 1]
                        : (byte)255;
                    buffer[destination + 2] = pixel < pixels.Length
                        ? pixels[pixel]
                        : (byte)255;
                    destination += 3;
                }
            }

            deflate.Write(buffer, 0, length);
            row += rows;
        }

        deflate.Flush();
    }

    /// <summary>
    /// 回填流对象的 /Length。关键是数字后面**不能直接跟空格再跟 ">>"**：
    /// 曾经写成 <c>/Length  89         &gt;&gt;</c>（定宽右补齐），PdfPig 的词法器
    /// 会把尾随空格读进数字里，导致整条流不可用——报错却是
    /// "No XObject with name /Im0 found on page 1"，完全指不到这里。
    /// 这里固定占位 10 字节：数字左对齐 + 空格补满，回填时先写数字再补空格，
    /// 且字典里数字与 ">>" 之间本来就有一个空格。
    /// </summary>
    private static void PatchDecimal(FileStream stream, long position, long value)
    {
        var text = value <= 0
            ? "0"
            : value.ToString(CultureInfo.InvariantCulture);
        var field = text.PadRight(LengthFieldWidth);
        stream.Position = position;
        stream.Write(Encoding.ASCII.GetBytes(field));
        stream.Position = stream.Length;
    }

    /// <summary>/Length 占位字段宽度（字节，不含数字与 ">>" 之间的那个空格）。</summary>
    private const int LengthFieldWidth = 10;

    private static void WriteTemp(FileStream stream, string value) =>
        stream.Write(Encoding.ASCII.GetBytes(value));

    /// <summary>
    /// 对象头单独一个方法：<c>WriteTemp(stream, $"...")</c> 会让编译器把 stream
    /// 当成插值处理器的 ref 参数，而 <c>_tempStream</c> 是 readonly 字段（CS1620）。
    /// </summary>
    private void WriteObjectHeader(int number) =>
        _tempStream.Write(Encoding.ASCII.GetBytes(
            number.ToString(CultureInfo.InvariantCulture) + " 0 obj\n"));

    /// <summary>
    /// FlateDecode 压缩。
    ///
    /// 必须用 <see cref="ZLibStream"/> 而不是 <see cref="DeflateStream"/>：PDF 的
    /// /FlateDecode 要的是 RFC 1950（zlib，带 2 字节头与 Adler-32 尾），
    /// 而 DeflateStream 只产出 RFC 1951 裸流。写裸流时自研的解码器"跳过前 2 字节"
    /// 也能读出内容，看起来一切正常，但真实消费端（PdfPig 已实测）会直接判失败——
    /// 表现为"页面 operations=0、一个字都取不到"，非常难查。
    /// </summary>
    private static byte[] Compress(byte[] payload)
    {
        using var buffer = new MemoryStream(payload.Length / 2 + 64);
        using (var deflate = new ZLibStream(
                   buffer,
                   CompressionLevel.Fastest,
                   leaveOpen: true))
        {
            deflate.Write(payload);
        }

        return buffer.ToArray();
    }

    /// <summary>
    /// 流对象只在对象体里放 payload + 一个换行；"endstream" 与对象尾由
    /// <see cref="Emit"/> 统一补。曾经把 "\nendstream\nendobj\n" 也写进对象体，
    /// 结果每个流都比声明的 /Length 多出 12 字节——消费端按 /Length 读流时会
    /// 吃到后面的关键字，整页一个字都取不到（报错还指向别处，极难排查）。
    /// </summary>
    private int AddStream(byte[] payload, string? extraDictionary = null)
    {
        var number = AddPlaceholder();
        _tempStream.Position = _tempStream.Length;
        WriteObjectHeader(number);
        var bodyStart = _tempStream.Position;
        var header = string.Format(
            CultureInfo.InvariantCulture,
            "<< /Length {0}{1} >>\nstream\n",
            payload.Length,
            string.IsNullOrEmpty(extraDictionary) ? string.Empty : $" {extraDictionary}");
        _tempStream.Write(Encoding.ASCII.GetBytes(header));
        _tempStream.Write(payload);
        // 收尾换行与 "endstream" 由 <see cref="EndStream"/> 统一补（Emit 拷贝完对象体后写）。
        // /Length 精确等于 payload 长度，不含这个换行。
        var bodyLength = _tempStream.Position - bodyStart;
        _objects[number - 1] = new PdfObjectEntry(
            number,
            [],
            bodyStart,
            bodyLength);
        return number;
    }

    /// <summary>
    /// 流对象收尾：<c>"\nendstream\n"</c>。临时文件那条路（<see cref="Emit"/> 的 else 分支）
    /// 与内联的流对象（<see cref="AddImage"/>）都用它，两边必须一致。
    /// </summary>
    private static readonly byte[] EndStream =
        Encoding.ASCII.GetBytes("\nendstream\n");

    private int AddPlaceholder()
    {
        _objects.Add(new PdfObjectEntry(_objects.Count + 1, [], 0, 0));
        return _objects.Count;
    }

    private int AddInline(byte[] body)
    {
        var number = AddPlaceholder();
        SetInline(number, body);
        return number;
    }

    private void SetInline(int number, byte[] body) =>
        _objects[number - 1] = new PdfObjectEntry(number, body, 0, 0);

    /// <summary>按对象号顺序输出全部对象，再补 xref 表与 trailer。</summary>
    private void Emit(Stream output, int infoNumber)
    {
        var header = Encoding.ASCII.GetBytes("%PDF-1.7\n%\u00E2\u00E3\u00CF\u00D3\n");
        output.Write(header);
        long written = header.Length;
        var offsets = new long[_objects.Count + 1];
        var buffer = new byte[CopyBufferSize];
        foreach (var entry in _objects)
        {
            offsets[entry.Number] = written;
            var prefix = Encoding.ASCII.GetBytes(
                entry.Number.ToString(CultureInfo.InvariantCulture) + " 0 obj\n");
            output.Write(prefix);
            written += prefix.Length;

            if (entry.InlineBody.Length > 0)
            {
                output.Write(entry.InlineBody);
                written += entry.InlineBody.Length;
            }
            else
            {
                // 临时文件里存的是"对象头之后到 payload 结束（含分隔换行）"；
                // 对象头与 "endstream" 都由这里补，偏移按对象号顺序累加。
                _tempStream.Position = entry.TempOffset;
                var remaining = entry.TempLength;
                while (remaining > 0)
                {
                    var read = _tempStream.Read(
                        buffer,
                        0,
                        (int)Math.Min(buffer.Length, remaining));
                    if (read <= 0)
                    {
                        break;
                    }

                    output.Write(buffer, 0, read);
                    remaining -= read;
                    written += read;
                }

                output.Write(EndStream);
                written += EndStream.Length;
            }

            output.Write(EndObject);
            written += EndObject.Length;
        }

        var xrefOffset = written;
        var builder = new StringBuilder();
        builder.Append("xref\n0 ")
            .Append((_objects.Count + 1).ToString(CultureInfo.InvariantCulture))
            .Append("\n0000000000 65535 f \n");
        for (var i = 1; i <= _objects.Count; i++)
        {
            builder.Append(offsets[i].ToString("D10", CultureInfo.InvariantCulture))
                .Append(" 00000 n \n");
        }

        builder.Append("trailer\n<< /Size ")
            .Append((_objects.Count + 1).ToString(CultureInfo.InvariantCulture))
            .Append(" /Root ")
            .Append(CatalogObjectNumber.ToString(CultureInfo.InvariantCulture))
            .Append(" 0 R /Info ")
            .Append(infoNumber.ToString(CultureInfo.InvariantCulture))
            .Append(" 0 R >>\nstartxref\n")
            .Append(xrefOffset.ToString(CultureInfo.InvariantCulture))
            .Append("\n%%EOF\n");
        output.Write(Encoding.ASCII.GetBytes(builder.ToString()));
        output.Flush();
    }

    private static readonly byte[] EndObject = Encoding.ASCII.GetBytes("\nendobj\n");

    private sealed record PdfObjectEntry(
        int Number,
        byte[] InlineBody,
        long TempOffset,
        long TempLength);}

/// <summary>PDF 字符串编码：非 ASCII 一律 UTF-16BE + BOM（中文标题必需）。</summary>
internal static class PdfStrings
{
    public static string TextString(string value)
    {
        var text = (value ?? string.Empty)
            .Replace('\r', ' ')
            .Replace('\n', ' ');
        if (text.Length == 0)
        {
            return "()";
        }

        if (text.Length > 300)
        {
            text = text[..300];
        }

        var ascii = text.All(value2 => value2 is >= (char)0x20 and <= (char)0x7E);
        if (ascii)
        {
            var builder = new StringBuilder("(");
            foreach (var value2 in text)
            {
                if (value2 is '(' or ')' or '\\')
                {
                    builder.Append('\\');
                }

                builder.Append(value2);
            }

            return builder.Append(')').ToString();
        }

        var hex = new StringBuilder("<FEFF");
        foreach (var value2 in text)
        {
            hex.Append(((ushort)value2).ToString("X4", CultureInfo.InvariantCulture));
        }

        return hex.Append('>').ToString();
    }
}
