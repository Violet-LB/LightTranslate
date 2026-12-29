using System.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using PdfSharpCore.Drawing;
using SharpPdfDocument = PdfSharpCore.Pdf.PdfDocument;
using SharpPdfDocumentOpenMode = PdfSharpCore.Pdf.IO.PdfDocumentOpenMode;
using SharpPdfReader = PdfSharpCore.Pdf.IO.PdfReader;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Writer;

namespace LightTranslate.Infrastructure.Documents.Pdf;

/// <summary>
/// 矢量页导出：用 PdfPig 的写出器把源 PDF 的页面**原样复制**（保留图片、曲线、公式与
/// 可选中文字），再按原文块位置写中文译文。
///
/// 译文页优先走"删除原文"路径：先用 PdfSharpCore（MIT）把翻译块内的文字算子从内容流里
/// 删掉，再把清理后的页面交给 PdfPig 复制并追加中文。这样不会用白底盖住背景/水印；
/// 删除失败时才退回白底遮盖。原文页始终复制未修改的源页。
///
/// 双语左右并排（默认）与 PDFMathTranslate / BabelDOC 的 dual 形态一致：每张源页合成一张
/// 加宽页，左边原文页、右边译文页，两边都是真正的矢量页；PdfPig 没有页面 XObject 合成，
/// 这一层由 PdfSharpCore 的 <see cref="XPdfForm"/> 完成。
/// </summary>
internal static class PdfVectorPageWriter
{
    /// <summary>矢量页正文中文字体：优先衬线（宋体风格），找不到再用仿宋/等线。
    /// Noto Serif SC 是 Windows 10+ 常见字体；Variable Font 的 glyf 轮廓可被 PdfPig 子集化。</summary>
    public static readonly IReadOnlyList<string> DefaultCandidates =
    [
        @"C:\Windows\Fonts\NotoSerifSC-VF.ttf",
        @"C:\Windows\Fonts\simfang.ttf",
        @"C:\Windows\Fonts\Deng.ttf",
        @"C:\Windows\Fonts\simkai.ttf",
        @"C:\Windows\Fonts\simsun.ttc"
    ];

    /// <summary>标题/粗体字体：中文论文标题用黑体加粗，等线 Bold 在 PdfPig 0.1.9 可子集化。</summary>
    public static readonly IReadOnlyList<string> BoldCandidates =
    [
        @"C:\Windows\Fonts\Dengb.ttf"
    ];

    private static readonly Lazy<TrueTypeFontLoadResult> CachedFont =
        new(() => TrueTypeFont.LoadCandidates(DefaultCandidates));

    private static readonly Lazy<TrueTypeFontLoadResult> CachedBoldFont =
        new(() => TrueTypeFont.LoadCandidates(BoldCandidates));

    /// <summary>加载矢量页用的正文中文字体（结果缓存；失败时返回 null 与中文说明）。</summary>
    public static TrueTypeFontLoadResult LoadFont() => CachedFont.Value;

    /// <summary>加载矢量页用的标题/粗体中文字体；不可用时返回 null，由调用方用正文代替。</summary>
    public static TrueTypeFontLoadResult LoadBoldFont() => CachedBoldFont.Value;

    /// <summary>
    /// 尝试生成矢量对照/仅译 PDF。不支持的情形返回 false，由调用方退回栅格方案：
    /// 页数不一致、页面有旋转、源文件打不开、字体不可用、PdfSharpCore 合成失败等。
    /// </summary>
    public static bool TryBuild(
        DocumentExportRequest request,
        TrueTypeFont font,
        Func<string, double, double, IReadOnlyList<string>> wrap,
        Func<string, double, double> measure,
        out byte[] bytes,
        out string message)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(font);
        bytes = [];
        message = string.Empty;

        var layout = request.Layout;
        if (layout.Kind != DocumentKind.Pdf ||
            layout.SourcePath.Length == 0 ||
            !File.Exists(layout.SourcePath) ||
            layout.Pages.Count == 0)
        {
            return false;
        }

        using var source = PdfDocument.Open(layout.SourcePath);
        if (source.NumberOfPages != layout.Pages.Count)
        {
            return false;
        }

        var pages = layout.Pages
            .OrderBy(page => page.PageNumber)
            .ToArray();
        foreach (var page in pages)
        {
            var sourcePage = source.GetPage(page.PageNumber);
            if (sourcePage.Rotation.Value % 360 != 0 ||
                Math.Abs(sourcePage.Width - page.Width) > 0.5 ||
                Math.Abs(sourcePage.Height - page.Height) > 0.5)
            {
                return false;
            }
        }

        // 先算每页的遮盖矩形（也就是"要翻译的文字区域"），再用它去删原文文字算子。
        var overlays = new Dictionary<int, DocumentPageOverlay>();
        var masksByPage = new List<IReadOnlyList<ScreenRect>>(pages.Length);
        foreach (var page in pages)
        {
            var overlay = DocumentOverlayPolicy.BuildPageOverlay(
                layout,
                page,
                1.0,
                DocumentOverlayLayoutMode.PreserveBlock);
            overlays[page.PageNumber] = overlay;
            masksByPage.Add(overlay.Masks
                .Select(mask => mask.Rect)
                .ToArray());
        }

        var redacted = PdfTextRedactor.TryRedact(
            layout.SourcePath,
            masksByPage,
            out var redactedBytes,
            out var removedOperators,
            out var redactMessage);
        using var redactedDocument = redacted
            ? PdfDocument.Open(redactedBytes)
            : null;

        var sideBySide = request.Content == DocumentExportContent.Bilingual &&
            request.DualLayout == DocumentDualLayout.SideBySide;
        var builder = new PdfDocumentBuilder();
        // PdfPig 0.1.9 的简单 TrueType 字体最多识别 255 个不同字形；中文论文整篇通常
        // 有上千个不同汉字，直接 AddTrueTypeFont 一个字体必然报
        // “Cannot support more than 255 separate characters”。这里按 240 字一批
        // 拆成多个字体子集，同一段落跨批时按字体边界切段绘制。
        var fontBuckets = new FontBuckets(builder, font.Path);
        var boldTypeface = LoadBoldFont().Font;
        var boldBuckets = boldTypeface is not null
            ? new FontBuckets(builder, boldTypeface.Path)
            : null;
        var translatedPageCount = 0;
        foreach (var page in pages)
        {
            if (request.Content == DocumentExportContent.Bilingual && !sideBySide)
            {
                // 原译交替：原文页原样复制，矢量文字可选中。
                builder.AddPage(source, page.PageNumber);
            }

            // 译文页：优先用删掉原文的页面，否则用原页并退回白底遮盖。
            var translated = builder.AddPage(
                redactedDocument ?? source,
                page.PageNumber);
            var pageHeight = page.Height > 0
                ? page.Height
                : translated.PageSize.Height;
            var overlay = overlays[page.PageNumber];
            var runs = PdfFlowLayout.BuildOverlayRuns(
                layout,
                overlay,
                wrap,
                measure);

            translated.NewContentStreamAfter();
            if (!redacted)
            {
                // 退化路径：白底遮盖（描边色也要设白，否则白框带黑边）。
                translated.SetTextAndFillColor(255, 255, 255);
                translated.SetStrokeColor(255, 255, 255);
                foreach (var mask in overlay.Masks)
                {
                    var rect = mask.Rect;
                    if (rect.IsEmpty || rect.Width <= 0 || rect.Height <= 0)
                    {
                        continue;
                    }

                    translated.DrawRectangle(
                        new PdfPoint(rect.Left, pageHeight - rect.Bottom),
                        rect.Width,
                        rect.Height,
                        0,
                        true);
                }
            }

            translated.SetTextAndFillColor(0, 0, 0);
            foreach (var run in runs)
            {
                if (string.IsNullOrEmpty(run.Text) || run.FontSize <= 0)
                {
                    continue;
                }

                var useBold = run.Bold && boldTypeface is not null && boldBuckets is not null;
                AddTextRun(
                    translated,
                    run,
                    pageHeight,
                    useBold ? boldBuckets! : fontBuckets,
                    useBold ? boldTypeface! : font);
            }

            translatedPageCount++;
        }

        var translatedBytes = builder.Build();
        var redactNote = redacted
            ? $"已从内容流删除原文文字（{removedOperators} 个文字算子）"
            : "原文未能删除，已退化为白底遮盖"
                + (redactMessage.Length > 0 ? $"，原因：{redactMessage}" : string.Empty);
        if (sideBySide)
        {
            if (!TryComposeSideBySide(
                    layout.SourcePath,
                    translatedBytes,
                    pages,
                    out bytes,
                    out var composeMessage))
            {
                message = composeMessage;
                return false;
            }

            message = $"已嵌入中文字体 {font.FamilyName}（左右并排矢量页：左原文页、右译文页，"
                + $"页宽加倍；{redactNote}；共 {translatedPageCount} 页）。";
            return true;
        }

        bytes = translatedBytes;
        message = $"已嵌入中文字体 {font.FamilyName}（矢量页：原文页保持可选中；"
            + $"{redactNote}；共 {translatedPageCount} 张译文页）。";
        return true;
    }

    /// <summary>把原页与译文页拼成一张加宽页（左原右译，均为矢量 Form XObject）。</summary>
    private static bool TryComposeSideBySide(
        string sourcePath,
        byte[] translatedBytes,
        IReadOnlyList<DocumentPageInfo> pages,
        out byte[] bytes,
        out string message)
    {
        bytes = [];
        message = string.Empty;
        try
        {
            using var original = SharpPdfReader.Open(sourcePath, SharpPdfDocumentOpenMode.Modify);
            using var translatedStream = new MemoryStream(translatedBytes);
            using var translated = SharpPdfReader.Open(
                translatedStream,
                SharpPdfDocumentOpenMode.Modify);
            if (original.PageCount != pages.Count || translated.PageCount != pages.Count)
            {
                message = "原页与译文页的数量不一致，无法左右并排合成。";
                return false;
            }

            using var dual = new SharpPdfDocument();
            using var left = XPdfForm.FromFile(sourcePath);
            using var right = XPdfForm.FromStream(new MemoryStream(translatedBytes));
            for (var index = 0; index < pages.Count; index++)
            {
                var originalPage = original.Pages[index];
                var translatedPage = translated.Pages[index];
                var originalWidth = originalPage.Width.Point;
                var translatedWidth = translatedPage.Width.Point;
                var height = Math.Max(originalPage.Height.Point, translatedPage.Height.Point);
                var page = dual.AddPage();
                page.Width = XUnit.FromPoint(originalWidth + translatedWidth);
                page.Height = XUnit.FromPoint(height);
                using var graphics = XGraphics.FromPdfPage(page);
                left.PageNumber = pages[index].PageNumber;
                graphics.DrawImage(left, new XRect(0, 0, originalWidth, height));
                right.PageNumber = index + 1;
                graphics.DrawImage(right, new XRect(originalWidth, 0, translatedWidth, height));
            }

            using var output = new MemoryStream();
            dual.Save(output, false);
            bytes = output.ToArray();
            return bytes.Length > 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            message = $"左右并排矢量页合成失败（{exception.Message}），已改用页图方案。";
            bytes = [];
            return false;
        }
    }

    /// <summary>
    /// 字体缺字形时把字符换成可显示的近似字符：模型的译文里常出现 ∗、✓、✗、≥ 等
    /// 符号，PdfPig 的 AddText 遇到缺字会直接抛异常，整个矢量页会因此退回栅格路径。
    /// 宁可少一个符号，也不能让整页排版降级。
    /// </summary>
    private static string SanitizeForFont(string text, TrueTypeFont font)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes())
        {
            if (font.HasGlyph(rune.Value))
            {
                builder.Append(rune.ToString());
                continue;
            }

            var replacement = rune.Value switch
            {
                0x2217 or 0x2218 => "*",
                0x2713 or 0x2714 => "√",
                0x2715 or 0x2716 or 0x2717 or 0x2718 => "×",
                0x2264 => "<=",
                0x2265 => ">=",
                0x2248 => "≈",
                0x00A0 or 0x2007 or 0x202F => " ",
                _ => "?"
            };
            foreach (var fallback in replacement.EnumerateRunes())
            {
                builder.Append(font.HasGlyph(fallback.Value) ? fallback.ToString() : "?");
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// 每个 PdfPig 简单 TrueType 字体最多只能有 255 个不同字形；中文整篇通常有上千个
    /// 不同汉字。这里按 240 字一批创建多个字体子集，并在绘制时按字体边界切段。
    /// </summary>
    private sealed class FontBuckets
    {
        private const int MaxCharsPerFont = 240;
        private readonly PdfDocumentBuilder _builder;
        private readonly byte[] _fontBytes;
        private readonly List<Bucket> _buckets = [];
        private readonly Dictionary<int, Bucket> _charToBucket = [];

        public FontBuckets(PdfDocumentBuilder builder, string path)
        {
            _builder = builder;
            _fontBytes = File.ReadAllBytes(path);
        }

        public PdfDocumentBuilder.AddedFont FontFor(Rune rune) => BucketFor(rune).Font;

        private Bucket BucketFor(Rune rune)
        {
            if (_charToBucket.TryGetValue(rune.Value, out var existing))
            {
                return existing;
            }

            Bucket bucket;
            if (_buckets.Count == 0 || _buckets[^1].Chars.Count >= MaxCharsPerFont)
            {
                bucket = new Bucket(_builder.AddTrueTypeFont(_fontBytes));
                _buckets.Add(bucket);
            }
            else
            {
                bucket = _buckets[^1];
            }

            bucket.Chars.Add(rune.Value);
            _charToBucket[rune.Value] = bucket;
            return bucket;
        }

        public IReadOnlyList<(PdfDocumentBuilder.AddedFont Font, string Text)> Split(
            string text)
        {
            var result = new List<(PdfDocumentBuilder.AddedFont, string)>();
            var builder = new StringBuilder();
            Bucket? current = null;
            foreach (var rune in text.EnumerateRunes())
            {
                var bucket = BucketFor(rune);
                if (current is not null && !ReferenceEquals(current, bucket))
                {
                    result.Add((current.Font, builder.ToString()));
                    builder.Clear();
                }

                current = bucket;
                builder.Append(rune.ToString());
            }

            if (current is not null && builder.Length > 0)
            {
                result.Add((current.Font, builder.ToString()));
            }

            return result;
        }

        private sealed class Bucket(PdfDocumentBuilder.AddedFont font)
        {
            public PdfDocumentBuilder.AddedFont Font { get; } = font;

            public HashSet<int> Chars { get; } = [];
        }
    }

    /// <summary>
    /// 画一行译文。左对齐的段落内非末行做两端对齐：逐字符绘制并把剩余宽度均分，
    /// 让中文段落像原文一样撑满栏宽（末行保持自然长度）。
    /// </summary>
    private static void AddTextRun(
        PdfPageBuilder page,
        PdfTextRun run,
        double pageHeight,
        FontBuckets fonts,
        TrueTypeFont metrics)
    {
        // PdfPig 的 AddText 以基线为定位点；我们的 TextRun 用"文字顶边"。
        var baseline = pageHeight - run.Top - run.FontSize;
        var text = SanitizeForFont(run.Text.TrimEnd(), metrics);
        if (text.Length == 0)
        {
            return;
        }

        if (run.JustifyRight > 0 && text.Length > 1)
        {
            var natural = metrics.MeasureWidth(text, run.FontSize);
            var target = run.JustifyRight - run.Left;
            if (natural > 0.1 && target > natural + 0.5)
            {
                var runes = text.EnumerateRunes().ToArray();
                if (runes.Length > 1)
                {
                    var gap = (target - natural) / (runes.Length - 1);
                    if (gap is > 0 and <= 6)
                    {
                        var x = run.Left;
                        foreach (var rune in runes)
                        {
                            var glyph = rune.ToString();
                            page.AddText(
                                glyph,
                                run.FontSize,
                                new PdfPoint(x, baseline),
                                fonts.FontFor(rune));
                            x += metrics.MeasureWidth(glyph, run.FontSize) + gap;
                        }

                        return;
                    }
                }
            }
        }

        var x2 = run.Left;
        foreach (var (bucketFont, segment) in fonts.Split(text))
        {
            page.AddText(
                segment,
                run.FontSize,
                new PdfPoint(x2, baseline),
                bucketFont);
            x2 += metrics.MeasureWidth(segment, run.FontSize);
        }
    }
}
