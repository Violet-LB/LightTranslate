using System.Buffers;
using System.Globalization;
using System.Text;
using LightTranslate.Core.Documents;

namespace LightTranslate.Infrastructure.Documents.Pdf;

/// <summary>
/// 页面上的一段文字。坐标原点在页面左上角、单位 PDF 点（与 Core 的
/// <see cref="DocumentBlock"/> 一致），写出内容流时才翻成左下角原点。
/// </summary>
public sealed record PdfTextRun(
    string Text,
    double Left,
    double Top,
    double FontSize,
    double MaxWidth,
    bool Bold = false,
    bool Italic = false)
{
    /// <summary>
    /// 非末行、左对齐的段落行需要两端对齐时，把行尾撑到这个右边界（PDF 点、左上角原点）；
    /// 0 表示不平铺。只对导出矢量/页图页有意义，阅读器不消费。
    /// </summary>
    public double JustifyRight { get; init; }
    public string? ActualText { get; init; }
}

/// <summary>遮盖矩形（左上角原点、PDF 点）。用于盖掉原页文字再回填译文。</summary>
public sealed record PdfMaskRect(double Left, double Top, double Width, double Height);

/// <summary>笔记表格的横线，左上角原点，数值为 PDF 点。正文仍是可选中文字。</summary>
public sealed record PdfRule(double Left, double Top, double Width, double Thickness, double Gray);

/// <summary>位图在页面上的贴图位置（PDF 点、左下角原点）。</summary>
public sealed record PdfImagePlacement(
    double Left,
    double Bottom,
    double Width,
    double Height);

public sealed record PdfInlineImage(PdfImageSource Image, PdfImagePlacement Placement);

/// <summary>
/// 一页的合成输入：位图打底 + 遮盖 + 一组文字。位图为 null 表示纯文字排版页
/// （Markdown 重排导出走这条路）。
/// </summary>
public sealed record PdfPagePlan(
    int PageNumber,
    double PageWidthPoints,
    double PageHeightPoints,
    PdfImageSource? Image,
    IReadOnlyList<PdfMaskRect> Masks,
    IReadOnlyList<PdfTextRun> TextRuns)
{
    /// <summary>
    /// 位图的贴图矩形。双语档要贴两次（左原文页、右译文页），
    /// 因此由合成阶段显式给出，内容流不再按"页面宽高"猜矩阵——
    /// 猜的结果是双语档把整页图横向拉伸一倍。
    /// </summary>
    public IReadOnlyList<PdfImagePlacement> ImagePlacements { get; init; } = [];
    public IReadOnlyList<PdfInlineImage> InlineImages { get; init; } = [];
    public IReadOnlyList<PdfRule> Rules { get; init; } = [];
}

/// <summary>
/// 合成为整页绘制计划的中间件：位图（全篇共用）+ 一页的文字与遮盖。
/// 写出器会把位图做成单个 XObject，所以这里只传引用不复制像素。
/// </summary>
public sealed record PdfPageComposite(
    int PageNumber,
    double PageWidthPoints,
    double PageHeightPoints,
    PdfImageSource? Image,
    IReadOnlyList<PdfMaskRect> Masks,
    IReadOnlyList<PdfTextRun> TextRuns)
{
    /// <summary>位图贴图矩形；空表示按整页贴一次（单页档的默认）。</summary>
    public IReadOnlyList<PdfImagePlacement> ImagePlacements { get; init; } = [];
    public IReadOnlyList<PdfInlineImage> InlineImages { get; init; } = [];
    public IReadOnlyList<PdfRule> Rules { get; init; } = [];

    public PdfPagePlan ToPlan() =>
        new(PageNumber, PageWidthPoints, PageHeightPoints, Image, Masks, TextRuns)
        {
            ImagePlacements = ImagePlacements,
            InlineImages = InlineImages, Rules = Rules
        };
}

/// <summary>
/// 待写入的整页位图。像素固定 BGRA32、原点左上角；写出时按 /DeviceRGB +
/// /FlateDecode 编码，<see cref="AlphaIsOpaque"/> 为 true 时跳过 /SMask。
/// </summary>
public sealed record PdfImageSource(
    int WidthPixels,
    int HeightPixels,
    int Stride,
    byte[] Pixels,
    bool AlphaIsOpaque)
{
    public static PdfImageSource FromBitmap(DocumentBitmap bitmap) =>
        new(
            bitmap.WidthPixels,
            bitmap.HeightPixels,
            bitmap.Stride,
            bitmap.Pixels,
            AlphaIsOpaque: true);

    /// <summary>每行实际字节数（BGRA32 至少 width × 4）。</summary>
    public int RowBytes => Math.Max(Math.Abs(Stride), WidthPixels * 4);
}

/// <summary>
/// 内容流编码。
///
/// 文字用 Identity-H：<c>&lt;glyphId&gt; Tj</c>，字形号来自子集字体，
/// 因此 PDF 里的中文可选中、可搜索、可复制（这是相对"整页位图"的关键差异）。
/// 每行文字单独一个 BT/ET，避免文本矩阵互相污染。
/// </summary>
public static class PdfPageComposer
{
    /// <summary>粗体的模拟描边宽度（相对字号的比例）。</summary>
    private const double BoldStrokeRatio = 0.03;

    /// <summary>模拟斜体的切变系数（tan 角）。</summary>
    private const double ItalicShear = 0.21;

    /// <summary>
    /// 编码一页的内容流。<paramref name="glyphIds"/> 由写出器在子集化之后提供，
    /// 保证内容流里的字形号与 FontFile2 里的顺序一致；缺失的码点会落成 0
    /// （.notdef，可见的空缺），但 ToUnicode 里仍保留它，复制出来的字符不会丢。
    /// </summary>
    public static byte[] EncodeContentStream(
        PdfPagePlan page,
        IReadOnlyDictionary<int, ushort> glyphIds)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(glyphIds);

        var writer = new ArrayBufferWriter<byte>(4096);
        if (page.Image is { } image && image.WidthPixels > 0 && image.HeightPixels > 0)
        {
            // 位图贴图。每个贴图矩形用一次 q … cm /Im0 Do Q：
            // 矩阵把"图像的 1×1 单位方块"映射到该矩形，因此 a/d 必须是**页面点尺寸**，
            // 不是像素数——写成像素数会把图像整幅放到页面之外。
            // d 取正值、f 取 0：图像空间第一行在顶部（与 BGRA 自上而下的行序一致），
            // 而 PDF 页面原点在左下角，正值 d 才能让第一行落在页顶。
            // 双语档由合成阶段给出两个矩形（左原文页、右译文页）；
            // 这里若只贴一次并铺满整个画布，左右两半会各拿到被拉伸一倍的原页。
            var placements = page.ImagePlacements.Count > 0
                ? page.ImagePlacements
                : [new PdfImagePlacement(
                    0,
                    0,
                    page.PageWidthPoints,
                    page.PageHeightPoints)];
            foreach (var placement in placements)
            {
                if (placement.Width <= 0 || placement.Height <= 0)
                {
                    continue;
                }

                Append(
                    writer,
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"q {F(placement.Width)} 0 0 {F(placement.Height)} "
                        + $"{F(placement.Left)} {F(placement.Bottom)} cm /Im0 Do Q\n"));
            }
        }

        for (var i = 0; i < page.InlineImages.Count; i++)
        {
            var placement = page.InlineImages[i].Placement;
            Append(writer, string.Create(CultureInfo.InvariantCulture,
                $"q {F(placement.Width)} 0 0 {F(placement.Height)} {F(placement.Left)} {F(placement.Bottom)} cm /Note{i} Do Q\n"));
        }

        foreach (var mask in page.Masks)
        {
            if (mask.Width <= 0 || mask.Height <= 0)
            {
                continue;
            }

            var x = mask.Left;
            var y = page.PageHeightPoints - mask.Top - mask.Height;
            Append(
                writer,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"q 1 1 1 rg {F(x)} {F(y)} {F(mask.Width)} {F(mask.Height)} re f Q\n"));
        }

        foreach (var line in page.Rules)
        {
            var y = page.PageHeightPoints - line.Top;
            Append(writer,string.Create(CultureInfo.InvariantCulture,
                $"q {F(line.Gray)} g {F(line.Left)} {F(y)} {F(line.Width)} {F(line.Thickness)} re f Q\n"));
        }

        foreach (var run in page.TextRuns)
        {
            AppendTextRun(writer, page, run, glyphIds);
        }

        return writer.WrittenSpan.ToArray();
    }

    /// <summary>该页用到的全部码点（子集字体据此挑选字形）。</summary>
    public static IReadOnlyCollection<int> CollectCodePoints(
        IEnumerable<PdfPagePlan> pages)
    {
        var used = new HashSet<int>();
        foreach (var page in pages)
        {
            foreach (var run in page.TextRuns)
            {
                foreach (var rune in run.Text.EnumerateRunes())
                {
                    used.Add(rune.Value);
                }
            }
        }

        return used;
    }

    /// <summary>
    /// 把"位图 + 一页的遮盖与译文"合成为绘制计划。
    ///
    /// Bilingual：页面宽度 = 原页宽 × 2 + 留白；整张位图铺满，右半再遮盖原文并回填译文，
    /// 左半保持原样（对照用）。TranslationOnly：单页，直接在原图上遮盖 + 回填。
    ///
    /// 「原译交替页」档的译文页按 TranslationOnly 调用本方法，再与
    /// <see cref="ComposeOriginalPage(int, double, double, DocumentBitmap)"/> 的原文页配对；
    /// 两者应共用同一个图像实例（见下面的 image 重载），写出器才能去重。
    /// </summary>
    public static PdfPageComposite ComposeRasterPage(
        int pageNumber,
        double pageWidth,
        double pageHeight,
        DocumentBitmap bitmap,
        DocumentPageOverlay overlay,
        IReadOnlyList<PdfTextRun> translationRuns,
        DocumentExportContent content)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        return ComposeRasterPage(
            pageNumber,
            pageWidth,
            pageHeight,
            PdfImageSource.FromBitmap(bitmap),
            overlay,
            translationRuns,
            content);
    }

    /// <summary>
    /// 与上面相同，但直接接收已建好的图像实例。交替页档用它让原文页与译文页
    /// 引用同一份位图——写出器可以把两页的 /Im0 指向同一个图像对象，文件不会翻倍。
    /// </summary>
    internal static PdfPageComposite ComposeRasterPage(
        int pageNumber,
        double pageWidth,
        double pageHeight,
        PdfImageSource image,
        DocumentPageOverlay overlay,
        IReadOnlyList<PdfTextRun> translationRuns,
        DocumentExportContent content)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(translationRuns);

        var masks = overlay.Masks
            .Where(mask => !mask.Rect.IsEmpty)
            .Select(mask => new PdfMaskRect(
                mask.Rect.Left,
                mask.Rect.Top,
                mask.Rect.Width,
                mask.Rect.Height))
            .ToArray();

        if (content != DocumentExportContent.Bilingual)
        {
            return new PdfPageComposite(
                pageNumber,
                pageWidth,
                pageHeight,
                image,
                masks,
                translationRuns)
            {
                ImagePlacements = [new PdfImagePlacement(0, 0, pageWidth, pageHeight)]
            };
        }

        // 双语档：左侧原页、右侧译文页，两边都贴**同一张整页图**（译文页上的
        // 差异来自遮盖与回填文字），中间留 12pt 分隔。
        const double gutter = 12.0;
        var shift = pageWidth + gutter;
        return new PdfPageComposite(
            pageNumber,
            (pageWidth * 2) + gutter,
            pageHeight,
            image,
            [.. masks.Select(mask => mask with { Left = mask.Left + shift })],
            [.. translationRuns.Select(run => run with { Left = run.Left + shift })])
        {
            ImagePlacements =
            [
                new PdfImagePlacement(0, 0, pageWidth, pageHeight),
                new PdfImagePlacement(shift, 0, pageWidth, pageHeight)
            ]
        };
    }

    /// <summary>
    /// 只铺整页原图的页：无遮盖、无文字层。
    /// 「原译交替页」档的原文页走这里——页面尺寸与源页一致，像素原样。
    /// </summary>
    public static PdfPageComposite ComposeOriginalPage(
        int pageNumber,
        double pageWidth,
        double pageHeight,
        DocumentBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        return ComposeOriginalPage(
            pageNumber,
            pageWidth,
            pageHeight,
            PdfImageSource.FromBitmap(bitmap));
    }

    /// <summary>
    /// 同上，但接收已建好的图像实例：与译文页共用一份位图时传同一个实例，
    /// 写出器才能让两页复用同一个图像对象。
    /// </summary>
    internal static PdfPageComposite ComposeOriginalPage(
        int pageNumber,
        double pageWidth,
        double pageHeight,
        PdfImageSource image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return new PdfPageComposite(
            pageNumber,
            pageWidth,
            pageHeight,
            image,
            [],
            [])
        {
            ImagePlacements = [new PdfImagePlacement(0, 0, pageWidth, pageHeight)]
        };
    }

    private static void AppendTextRun(
        ArrayBufferWriter<byte> writer,
        PdfPagePlan page,
        PdfTextRun run,
        IReadOnlyDictionary<int, ushort> glyphIds)
    {
        if (string.IsNullOrEmpty(run.Text) || run.FontSize <= 0)
        {
            return;
        }

        var baseline = page.PageHeightPoints - run.Top - run.FontSize;
        var builder = new StringBuilder(64);
        if (!string.IsNullOrEmpty(run.ActualText))
            builder.Append("/Span << /ActualText <FEFF")
                .Append(Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(run.ActualText)))
                .Append("> >> BDC\n");
        builder.Append("BT 0 g /F1 ")
            .Append(F(run.FontSize))
            .Append(" Tf ");
        if (run.Bold)
        {
            builder.Append(F(run.FontSize * BoldStrokeRatio)).Append(" w 2 Tr ");
        }

        if (run.Italic)
        {
            // 模拟斜体：PDF 没有斜体字形时用切变矩阵，和 Word 的做法一致。
            builder.Append("1 0 ")
                .Append(F(ItalicShear))
                .Append(" 1 ")
                .Append(F(run.Left))
                .Append(' ')
                .Append(F(baseline))
                .Append(" Tm ");
        }
        else
        {
            builder.Append(F(run.Left))
                .Append(' ')
                .Append(F(baseline))
                .Append(" Td ");
        }

        builder.Append('<');
        foreach (var rune in run.Text.EnumerateRunes())
        {
            var glyph = glyphIds.TryGetValue(rune.Value, out var found)
                ? found
                : (ushort)0;
            builder.Append(glyph.ToString("X4", CultureInfo.InvariantCulture));
        }

        builder.Append("> Tj ");
        if (run.Bold)
        {
            builder.Append("0 Tr ");
        }

        builder.Append("ET\n");
        if (!string.IsNullOrEmpty(run.ActualText)) builder.Append("EMC\n");
        Append(writer, builder.ToString());
    }

    private static void Append(ArrayBufferWriter<byte> writer, string value)
    {
        var max = Encoding.UTF8.GetMaxByteCount(value.Length);
        var span = writer.GetSpan(max);
        var written = Encoding.UTF8.GetBytes(value, span);
        writer.Advance(written);
    }

    /// <summary>PDF 数字：最多 4 位小数、去掉尾随零，绝不出现本地化逗号。</summary>
    internal static string F(double value)
    {
        var rounded = Math.Round(value, 4, MidpointRounding.AwayFromZero);
        return rounded == 0
            ? "0"
            : rounded.ToString("0.####", CultureInfo.InvariantCulture);
    }
}
