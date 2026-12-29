using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Infrastructure.Documents.Pdf;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// PDF 导出。
///
/// 两条路径：
/// ① 源文件是 PDF 且还在磁盘上：按页渲染位图（PDFtoImage），原页原样铺底，
///    译文作为**真正的文字层**写在遮盖矩形之上——所以导出件可选中、可搜索；
/// ② 其它情况（Markdown 输入、源 PDF 已删除）：用嵌入字体重新排版
///    （标题层级、段落、列表、表格、图注 + 页码），同样是文字层。
///
/// 中文字体找不到时降级为"只嵌拉丁字体"，并在 Message 里如实说明——绝不静默画方块。
/// </summary>
public sealed class PdfDocumentExporter : IDocumentExporter
{
    /// <summary>渲染倍率：位图像素 ÷ PDF 点。2.0 约 144 DPI，够清晰又不过分占体积。</summary>
    public const double DefaultRenderScale = 2.0;

    private readonly IReadOnlyList<IDocumentReader> _readers;
    private readonly IDocumentPageRenderer _renderer;
    private readonly Func<TrueTypeFontLoadResult> _fontLoader;
    private readonly double _renderScale;

    public PdfDocumentExporter(
        IReadOnlyList<IDocumentReader> readers,
        IDocumentPageRenderer renderer,
        Func<TrueTypeFontLoadResult>? fontLoader = null,
        double renderScale = DefaultRenderScale)
    {
        _readers = readers ?? throw new ArgumentNullException(nameof(readers));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _fontLoader = fontLoader ?? LoadDefaultFont;
        _renderScale = renderScale > 0 ? renderScale : DefaultRenderScale;
    }

    public DocumentExportFormat Format => DocumentExportFormat.Pdf;

    public bool CanExport(DocumentLayout layout) =>
        layout is not null && (layout.Pages.Count > 0 || layout.Blocks.Count > 0);

    public async Task<DocumentExportResult> ExportAsync(
        DocumentExportRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Format != DocumentExportFormat.Pdf)
        {
            return DocumentExportResult.Failed("PDF 导出器只处理 .pdf 目标。");
        }

        if (!CanExport(request.Layout))
        {
            return DocumentExportResult.Failed("这篇文档没有可导出的内容。");
        }

        var notes = new List<string>();
        return await DocumentExportFile.WriteAsync(
            request.TargetPath,
            async (path, token) =>
            {
                // 优先矢量页：源 PDF 的页面原样复制，只在译文页末尾追加遮盖与中文文字。
                // 原页、译文页都是真正的矢量 PDF 页，不再是整页截图。
                if (TryComposeVectorPages(request, notes, out var vectorBytes))
                {
                    await File.WriteAllBytesAsync(path, vectorBytes, token);
                    return;
                }

                var font = _fontLoader();
                if (font.Message.Length > 0)
                {
                    notes.Add(font.Message);
                }

                await using var stream = new FileStream(
                    path,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    1 << 16,
                    useAsync: true);
                using var writer = new PdfDocumentWriter
                {
                    Font = font.Font,
                    Title = request.Layout.Title
                };
                if (CanComposeRasterPages(request.Layout))
                {
                    try
                    {
                        ComposeRasterPages(writer, request, notes, token);
                    }
                    catch (Exception exception) when (exception is IOException or
                        InvalidDataException or NotSupportedException or
                        InvalidOperationException or DllNotFoundException)
                    {
                        notes.Add(
                            $"按原页排版失败（{exception.Message}），改为按译文重新排版。");
                        writer.ResetPages();
                        ReflowPages(writer, request);
                    }
                }
                else
                {
                    if (request.Layout.Kind == DocumentKind.Pdf)
                    {
                        notes.Add("源 PDF 已不在磁盘上，导出的是按译文重新排版的版本。");
                    }

                    ReflowPages(writer, request);
                }

                if (writer.PageCount == 0)
                {
                    throw new InvalidDataException(
                        $"没有生成任何页面（blocks={request.Layout.Blocks.Count} "
                        + $"pages={request.Layout.Pages.Count} kind={request.Layout.Kind} "
                        + $"raster={CanComposeRasterPages(request.Layout)}）。");
                }

                writer.Write(stream);
                AppendFontNotes(writer, notes);
            },
            cancellationToken,
            () => Join(notes));
    }

    /// <summary>
    /// 矢量页导出：原/译页面都保留矢量内容，只在译文页里追加遮盖与文字。
    /// 返回 false 时调用方退回栅格/重排方案；失败原因写进 notes 供导出结果展示。
    /// </summary>
    private static bool TryComposeVectorPages(
        DocumentExportRequest request,
        List<string> notes,
        out byte[] bytes)
    {
        bytes = [];
        var typeface = PdfVectorPageWriter.LoadFont().Font;
        if (typeface is null)
        {
            notes.Add(PdfVectorPageWriter.LoadFont().Message);
            return false;
        }

        try
        {
            if (!PdfVectorPageWriter.TryBuild(
                    request,
                    typeface,
                    (text, size, width) => typeface.WrapText(text, size, width),
                    (text, size) => typeface.MeasureWidth(text, size),
                    out bytes,
                    out var message))
            {
                return false;
            }

            if (message.Length > 0)
            {
                notes.Add(message);
            }

            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // 矢量页是"优先尝试"路径：第三方解析/字体子集化遇到未支持的 PDF 时
            // 必须退回页图方案，不能让整个导出失败（用户仍应拿到可用的 PDF）。
            notes.Add($"矢量页合成失败（{exception.Message}），已改用页图方案。");
            return false;
        }
    }

    /// <summary>能否按原页合成：源是 PDF、文件还在、且有读取器认领它。</summary>
    private bool CanComposeRasterPages(DocumentLayout layout) =>
        layout.Kind == DocumentKind.Pdf &&
        layout.SourcePath.Length > 0 &&
        File.Exists(layout.SourcePath) &&
        _readers.Any(reader => reader.CanRead(layout.SourcePath));

    private void ComposeRasterPages(
        PdfDocumentWriter writer,
        DocumentExportRequest request,
        List<string> notes,
        CancellationToken cancellationToken)
    {
        var layout = request.Layout;
        var scale = Math.Clamp(
            request.FontScale,
            DocumentOverlayPolicy.MinFontScale,
            1.5);
        var clippedPages = new List<int>();
        // 「原译交替页」只对双语 PDF 有意义：仅译文档本来就只有一页份内容，
        // 忽略该排布即可；Markdown 导出不看 DualLayout。
        var alternating = request.Content == DocumentExportContent.Bilingual &&
            request.DualLayout == DocumentDualLayout.AlternatingPages;
        foreach (var page in layout.Pages.OrderBy(page => page.PageNumber))
        {
            cancellationToken.ThrowIfCancellationRequested();
            DocumentBitmap? bitmap;
            try
            {
                bitmap = _renderer.RenderPage(
                    layout.SourcePath,
                    layout.Kind,
                    page.PageNumber,
                    _renderScale);
            }
            catch (Exception exception) when (exception is IOException or
                InvalidDataException or NotSupportedException or
                InvalidOperationException or DllNotFoundException)
            {
                notes.Add($"第 {page.PageNumber} 页渲染失败（{exception.Message}），该页被跳过。");
                continue;
            }

            if (bitmap is null || bitmap.WidthPixels <= 0 ||
                bitmap.HeightPixels <= 0 || bitmap.Pixels.Length == 0)
            {
                notes.Add($"第 {page.PageNumber} 页渲染为空，该页被跳过。");
                continue;
            }

            // 导出走"按原文块位置"模式：每个段落回到原块左上角与宽度重排，
            // 对应 PDFMathTranslate 的按排版翻译；阅读器仍用顺栏模式保证可读性。
            var overlay = DocumentOverlayPolicy.BuildPageOverlay(
                layout,
                page,
                scale,
                DocumentOverlayLayoutMode.PreserveBlock);
            if (overlay.OverflowingBlockIds.Count > 0)
            {
                clippedPages.Add(page.PageNumber);
            }
            var runs = PdfFlowLayout.BuildOverlayRuns(
                layout,
                overlay,
                (text, size, width) => writer.WrapText(text, size, width),
                writer.MeasureText);
            var pageWidth = page.Width > 0 ? page.Width : bitmap.PageWidthPoints;
            var pageHeight = page.Height > 0 ? page.Height : bitmap.PageHeightPoints;
            if (alternating)
            {
                // 每张源页输出两页：原文页（原尺寸、无遮盖无文字）在前，
                // 译文页（原尺寸、页图 + 遮盖 + 矢量文字层）在后。
                // 两页共用同一个图像实例，写出器可让两页的 /Im0 指向同一图像对象。
                var image = PdfImageSource.FromBitmap(bitmap);
                writer.AddPage(PdfPageComposer.ComposeOriginalPage(
                    page.PageNumber,
                    pageWidth,
                    pageHeight,
                    image));
                // 译文页复用"单页仅译文"形态：传 Bilingual 会得到左右并排的加宽页。
                writer.AddPage(PdfPageComposer.ComposeRasterPage(
                    page.PageNumber,
                    pageWidth,
                    pageHeight,
                    image,
                    overlay,
                    runs,
                    DocumentExportContent.TranslationOnly));
                continue;
            }

            writer.AddPage(PdfPageComposer.ComposeRasterPage(
                page.PageNumber,
                pageWidth,
                pageHeight,
                bitmap,
                overlay,
                runs,
                request.Content));
        }

        if (writer.PageCount == 0)
        {
            throw new InvalidDataException("所有页面都没能渲染出位图。");
        }

        if (clippedPages.Count > 0)
        {
            notes.Add(
                $"第 {string.Join("、", clippedPages)} 页有译文在最小字号下仍超出原文区域，"
                + "已按原区域截断；完整译文可在阅读器里查看。");
        }
    }

    private static void ReflowPages(
        PdfDocumentWriter writer,
        DocumentExportRequest request) =>
        writer.AddPages(PdfFlowLayout.BuildReflowPages(
            request.Layout,
            request.Content,
            (text, size, width) => writer.WrapText(text, size, width)));

    private static void AppendFontNotes(
        PdfDocumentWriter writer,
        List<string> notes)
    {
        if (writer.MissingCharacters.Count > 0)
        {
            var sample = new string([.. writer.MissingCharacters.Take(12)]);
            notes.Add(
                $"字体缺少 {writer.MissingCharacters.Count} 个字符的字形"
                + $"（例如 {sample}），这些字符在 PDF 里是空缺。");
        }
    }

    private static string Join(IReadOnlyList<string> notes) =>
        notes.Count == 0 ? string.Empty : string.Join(" ", notes);

    /// <summary>没有中文字体时退而求其次的拉丁字体。</summary>
    internal static readonly IReadOnlyList<string> LatinFallbacks =
    [
        @"C:\Windows\Fonts\arial.ttf",
        @"C:\Windows\Fonts\segoeui.ttf",
        @"C:\Windows\Fonts\tahoma.ttf",
        @"C:\Windows\Fonts\calibri.ttf",
        @"C:\Windows\Fonts\times.ttf"
    ];

    /// <summary>
    /// 首选中文字体，其次拉丁字体。Message 里写清用的是哪一个、是否发生了降级。
    /// </summary>
    internal static TrueTypeFontLoadResult LoadDefaultFont()
    {
        var result = TrueTypeFont.LoadCandidates(
            [.. TrueTypeFont.DefaultCandidates, .. LatinFallbacks]);
        if (result.Font is null || IsChineseCapable(result.Font))
        {
            return result;
        }

        return new TrueTypeFontLoadResult(
            result.Font,
            $"未能嵌入中文字体，已降级为拉丁字体 {result.Font.FamilyName}，中文将无法显示。");
    }

    private static bool IsChineseCapable(TrueTypeFont font) =>
        font.GlyphId('中') != 0 && font.GlyphId('译') != 0;
}

/// <summary>
/// 排版层：把 Core 的块 / 覆盖层变成 <see cref="PdfTextRun"/> 序列。
/// 它不认识字体，只接收一个"折行函数"，因此可单测。
/// </summary>
internal static class PdfFlowLayout
{
    private const double PageWidth = 595.28;
    private const double PageHeight = 841.89;
    private const double Margin = 56.7;
    private const double BodyFontSize = 10.5;
    private const double CaptionFontSize = 9.0;
    private const double CodeFontSize = 9.0;
    private const double LineHeightRatio = 1.55;
    private const double SpaceAfterRatio = 0.5;
    private const double BodyIndent = 0.0;
    private const double QuoteIndent = 18.0;

    private static double ContentWidth => PageWidth - (Margin * 2);

    /// <summary>
    /// 覆盖层 → 文字绘制指令。字号取自块样式；导出按块回填时保持原文的
    /// 对齐方式（居中块居中）、首行缩进与实测行距，块放不下时允许向下少量溢出
    /// （由 <see cref="DocumentOverlayPolicy"/> 已经算过缩放档）。
    /// </summary>
    public static IReadOnlyList<PdfTextRun> BuildOverlayRuns(
        DocumentLayout layout,
        DocumentPageOverlay overlay,
        Func<string, double, double, IReadOnlyList<string>> wrap,
        Func<string, double, double>? measure = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(wrap);

        var runs = new List<PdfTextRun>();
        foreach (var item in overlay.Items.OrderBy(item => item.ReadingOrder))
        {
            if (item.Rect.IsEmpty || string.IsNullOrWhiteSpace(item.Text))
            {
                continue;
            }

            var block = layout.FindBlock(item.BlockId);
            var style = block?.Style ?? DocumentBlockStyle.Empty;
            var baseSize = style.FontSize > 0
                ? style.FontSize
                : layout.BodyFontSize > 0 ? layout.BodyFontSize : 10.0;
            var fontSize = Math.Max(
                4.0,
                baseSize * Math.Clamp(item.FontScale, 0.1, 1.5));
            var maxWidth = Math.Max(fontSize, item.Rect.Width);
            var lineHeightRatio = item.LineHeightRatio is > 0 and <= 2.5
                ? item.LineHeightRatio
                : LineHeightRatio;
            var lineHeight = fontSize * lineHeightRatio;
            // 居中块（论文标题、作者行）必须按原文居中，否则视觉上整段左移。
            var centered = style.Centered && measure is not null;
            // 首行缩进按字号缩放：译文缩小时缩进跟着缩，不会相对过大。
            var indent = centered
                ? 0
                : style.FirstLineIndentPoints *
                    Math.Clamp(item.FontScale, 0.3, 1.0);
            var bold = style.Bold ||
                block?.Kind is DocumentBlockKind.Heading;
            var displayText = NormalizeMathText(item.Text);

            // 兜底：即使调用方没把避让区挂在 item 上，也从同页的图/表/公式块重新取。
            var avoidRects = item.AvoidRects;
            if (avoidRects.Count == 0)
            {
                avoidRects = layout.Blocks
                    .Where(other => other.PageNumber == overlay.PageNumber &&
                        other.Kind is DocumentBlockKind.Figure or
                            DocumentBlockKind.Table or
                            DocumentBlockKind.Formula or
                            DocumentBlockKind.Code)
                    .Select(other => other.Rect)
                    .ToArray();
            }

            var produced = new List<(string Text, double Left, double Top, double Width, bool Last)>();
            if (avoidRects.Count == 0)
            {
                var lines = wrap(displayText, fontSize, maxWidth);
                var top = item.Rect.Top;
                for (var lineIndex = 0; lineIndex < lines.Count; lineIndex++)
                {
                    if (item.ClipToRect && top + lineHeight > item.Rect.Bottom + 0.01)
                    {
                        break;
                    }

                    var left = item.Rect.Left;
                    if (centered && measure is not null)
                    {
                        var width = measure(lines[lineIndex], fontSize);
                        left += Math.Max(0, (maxWidth - width) / 2);
                    }
                    else if (lineIndex == 0 && indent > 0)
                    {
                        left = Math.Min(
                            left + indent,
                            Math.Max(left, item.Rect.Right - fontSize));
                    }

                    produced.Add((
                        lines[lineIndex],
                        left,
                        top,
                        centered ? maxWidth : Math.Max(fontSize, item.Rect.Right - left),
                        lineIndex == lines.Count - 1));
                    top += lineHeight;
                }
            }
            else
            {
                // 逐行绕开插图/表格：行在图片上方时按整块宽度排，行与图片同一纵向
                // 区间时把宽度收窄到图片旁边，和原文的文字环绕一致。
                var remaining = displayText.Trim();
                var top = item.Rect.Top;
                var lineIndex = 0;
                while (remaining.Length > 0 && lineIndex < 400)
                {
                    if (item.ClipToRect && top + lineHeight > item.Rect.Bottom + 0.01)
                    {
                        break;
                    }

                    var (bandLeft, bandWidth) = AvailableBand(
                        item.Rect.Left,
                        item.Rect.Right,
                        top,
                        top + lineHeight,
                        avoidRects,
                        fontSize);
                    if (lineIndex == 0 && !centered && indent > 0)
                    {
                        bandLeft = Math.Min(
                            bandLeft + indent,
                            Math.Max(bandLeft, item.Rect.Right - fontSize));
                    }

                    if (centered && measure is not null)
                    {
                        bandLeft = item.Rect.Left;
                        bandWidth = maxWidth;
                    }

                    var wrapped = wrap(remaining, fontSize, bandWidth);
                    var line = wrapped.Count > 0 ? wrapped[0] : remaining;
                    if (line.Length == 0)
                    {
                        break;
                    }

                    var consumed = line.Length;
                    if (!remaining.StartsWith(line, StringComparison.Ordinal))
                    {
                        var found = remaining.IndexOf(line, StringComparison.Ordinal);
                        consumed = found >= 0 ? found + line.Length : line.Length;
                    }

                    remaining = remaining[consumed..].TrimStart();
                    var last = remaining.Length == 0;
                    var lineLeft = bandLeft;
                    if (centered && measure is not null)
                    {
                        lineLeft += Math.Max(0, (maxWidth - measure(line, fontSize)) / 2);
                    }

                    produced.Add((
                        line,
                        lineLeft,
                        top,
                        Math.Max(fontSize, bandWidth),
                        last));
                    top += lineHeight;
                    lineIndex++;
                }
            }

            foreach (var line in produced)
            {
                var justifyRight = !centered &&
                    item.ClipToRect &&
                    !line.Last &&
                    !string.IsNullOrWhiteSpace(line.Text)
                        ? line.Left + line.Width
                        : 0;
                runs.Add(new PdfTextRun(
                    line.Text,
                    line.Left,
                    line.Top,
                    fontSize,
                    line.Width,
                    bold,
                    style.Italic)
                {
                    JustifyRight = justifyRight
                });
            }
        }

        return runs;
    }

    private static readonly (string Command, string Replacement)[] MathCommands =
    [
        ("\\tau", "τ"), ("\\theta", "θ"), ("\\lambda", "λ"), ("\\mu", "μ"),
        ("\\sigma", "σ"), ("\\pi", "π"), ("\\epsilon", "ε"), ("\\phi", "φ"),
        ("\\omega", "ω"), ("\\Delta", "Δ"), ("\\Omega", "Ω"), ("\\alpha", "α"),
        ("\\beta", "β"), ("\\gamma", "γ"), ("\\delta", "δ"),
        ("\\leq", "≤"), ("\\le", "≤"), ("\\geq", "≥"), ("\\ge", "≥"),
        ("\\times", "×"), ("\\cdot", "·"), ("\\in", "∈"), ("\\infty", "∞"),
        ("\\sum", "∑"), ("\\int", "∫"), ("\\partial", "∂"), ("\\to", "→"),
        ("\\max", "max"), ("\\min", "min"), ("\\log", "log"), ("\\exp", "exp"),
        ("\\mathrm", ""), ("\\mathbb", ""), ("\\text", ""), ("\\operatorname", "")
    ];

    private static readonly Regex ScriptRegex = new(
        @"([_^])\{([^{}]+)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex FractionRegex = new(
        @"\\frac\{([^{}]*)\}\{([^{}]*)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex SqrtRegex = new(
        @"\\sqrt\{([^{}]*)\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// 把模型带回来的 LaTeX 片段转成可读的 Unicode 文本（τ、≤、下标等），
    /// 去掉 $ 和多余命令。独立公式块仍保留原 PDF 矢量公式，这里只处理正文行内公式。
    /// </summary>
    private static string NormalizeMathText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var value = text.Replace("$", string.Empty, StringComparison.Ordinal);
        value = FractionRegex.Replace(value, "($1)/($2)");
        value = SqrtRegex.Replace(value, "√($1)");
        foreach (var (command, replacement) in MathCommands)
        {
            value = value.Replace(command, replacement, StringComparison.Ordinal);
        }

        value = value
            .Replace("\\left", string.Empty, StringComparison.Ordinal)
            .Replace("\\right", string.Empty, StringComparison.Ordinal)
            .Replace("\\quad", " ", StringComparison.Ordinal)
            .Replace("\\qquad", " ", StringComparison.Ordinal)
            .Replace("\\,", string.Empty, StringComparison.Ordinal)
            .Replace("\\;", string.Empty, StringComparison.Ordinal)
            .Replace("\\!", string.Empty, StringComparison.Ordinal);
        value = ScriptRegex.Replace(value, match =>
        {
            var script = match.Groups[1].Value;
            var content = match.Groups[2].Value;
            var mapped = MapScript(content, script == "^");
            return mapped.Length > 0 ? mapped : script + content;
        });
        value = SingleScriptRegex.Replace(value, match =>
        {
            var script = match.Groups[1].Value;
            var content = match.Groups[2].Value;
            var mapped = MapScript(content, script == "^");
            return mapped.Length > 0 ? mapped : match.Value;
        });
        value = BraceRegex.Replace(value, "$1");
        value = Regex.Replace(value, @"\s{2,}", " ");
        return value.Trim();
    }

    private static readonly Dictionary<char, char> Subscripts = new()
    {
        ['0'] = '₀', ['1'] = '₁', ['2'] = '₂', ['3'] = '₃', ['4'] = '₄',
        ['5'] = '₅', ['6'] = '₆', ['7'] = '₇', ['8'] = '₈', ['9'] = '₉',
        ['+'] = '₊', ['-'] = '₋', ['='] = '₌', ['('] = '₍', [')'] = '₎',
        ['a'] = 'ₐ', ['e'] = 'ₑ', ['h'] = 'ₕ', ['i'] = 'ᵢ', ['j'] = 'ⱼ',
        ['k'] = 'ₖ', ['l'] = 'ₗ', ['m'] = 'ₘ', ['n'] = 'ₙ', ['o'] = 'ₒ',
        ['p'] = 'ₚ', ['r'] = 'ᵣ', ['s'] = 'ₛ', ['t'] = 'ₜ', ['u'] = 'ᵤ',
        ['v'] = 'ᵥ', ['x'] = 'ₓ'
    };

    private static readonly Dictionary<char, char> Superscripts = new()
    {
        ['0'] = '⁰', ['1'] = '¹', ['2'] = '²', ['3'] = '³', ['4'] = '⁴',
        ['5'] = '⁵', ['6'] = '⁶', ['7'] = '⁷', ['8'] = '⁸', ['9'] = '⁹',
        ['+'] = '⁺', ['-'] = '⁻', ['='] = '⁼', ['('] = '⁽', [')'] = '⁾',
        ['a'] = 'ᵃ', ['b'] = 'ᵇ', ['c'] = 'ᶜ', ['d'] = 'ᵈ', ['e'] = 'ᵉ',
        ['f'] = 'ᶠ', ['g'] = 'ᵍ', ['h'] = 'ʰ', ['i'] = 'ⁱ', ['j'] = 'ʲ',
        ['k'] = 'ᵏ', ['l'] = 'ˡ', ['m'] = 'ᵐ', ['n'] = 'ⁿ', ['o'] = 'ᵒ',
        ['p'] = 'ᵖ', ['r'] = 'ʳ', ['s'] = 'ˢ', ['t'] = 'ᵗ', ['u'] = 'ᵘ',
        ['v'] = 'ᵛ', ['w'] = 'ʷ', ['x'] = 'ˣ', ['y'] = 'ʸ', ['z'] = 'ᶻ'
    };

    private static string MapScript(string content, bool superscript)
    {
        var map = superscript ? Superscripts : Subscripts;
        var builder = new System.Text.StringBuilder(content.Length);
        foreach (var ch in content)
        {
            if (!map.TryGetValue(ch, out var mapped))
            {
                return string.Empty;
            }

            builder.Append(mapped);
        }

        return builder.ToString();
    }

    private static readonly Regex SingleScriptRegex = new(
        @"([_^])([A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BraceRegex = new(
        @"\{([^{}]{1,16})\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// 当前行可用的横坐标区间：与图片/表格同一纵向区间时，按其左/右剩余空间选较宽的一侧。
    /// </summary>
    private static (double Left, double Width) AvailableBand(
        double left,
        double right,
        double top,
        double bottom,
        IReadOnlyList<ScreenRect> avoidRects,
        double fontSize)
    {
        var bandLeft = left;
        var bandRight = right;
        foreach (var rect in avoidRects)
        {
            if (rect.Bottom <= top || rect.Top >= bottom ||
                rect.Right <= bandLeft || rect.Left >= bandRight)
            {
                continue;
            }

            var leftSpace = rect.Left - bandLeft;
            var rightSpace = bandRight - rect.Right;
            if (leftSpace >= rightSpace && leftSpace >= fontSize * 2)
            {
                bandRight = Math.Min(bandRight, rect.Left - 3);
            }
            else if (rightSpace >= fontSize * 2)
            {
                bandLeft = Math.Max(bandLeft, rect.Right + 3);
            }
            else
            {
                bandRight = Math.Min(bandRight, rect.Left - 3);
                if (bandRight - bandLeft < fontSize * 2)
                {
                    bandLeft = left;
                    bandRight = right;
                }
            }
        }

        return (bandLeft, Math.Max(fontSize, bandRight - bandLeft));
    }

    /// <summary>
    /// 重排：Markdown 输入（或源 PDF 已丢失）→ A4 文字页。
    /// 双语档"原文一段 + 译文一段"，仅译文档只出译文（缺译文时回落原文）。
    /// </summary>
    public static IReadOnlyList<PdfPageComposite> BuildReflowPages(
        DocumentLayout layout,
        DocumentExportContent content,
        Func<string, double, double, IReadOnlyList<string>> wrap)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(wrap);

        var cursor = new FlowCursor(wrap);
        if (layout.Title.Length > 0)
        {
            cursor.Write(
                layout.Title,
                17.0,
                bold: true,
                indent: BodyIndent,
                spaceAfter: 10.0);
        }

        foreach (var block in layout.Blocks.OrderBy(block => block.ReadingOrder))
        {
            if (block.Kind == DocumentBlockKind.Figure)
            {
                var alt = ExtractImageAlt(block.Text);
                if (alt.Length > 0)
                {
                    cursor.Write(
                        $"[图片：{alt}]",
                        CaptionFontSize,
                        italic: true,
                        indent: BodyIndent,
                        spaceAfter: 4.0);
                }

                continue;
            }

            var translation = (block.Translation ?? string.Empty).Trim();
            if (content == DocumentExportContent.Bilingual)
            {
                WriteBlock(cursor, block.Text, block.Kind, translation: false);
                if (translation.Length > 0)
                {
                    WriteBlock(cursor, translation, block.Kind, translation: true);
                }

                continue;
            }

            // 仅译文档：没有译文的块回落原文，否则用户会以为文档缺内容。
            WriteBlock(
                cursor,
                translation.Length > 0 ? translation : block.Text,
                block.Kind,
                translation: translation.Length > 0);
        }

        var pages = cursor.ToPages();
        return AddPageNumbers(pages);
    }

    private static IReadOnlyList<PdfPageComposite> AddPageNumbers(
        IReadOnlyList<PdfPageComposite> pages)
    {
        if (pages.Count <= 1)
        {
            return pages;
        }

        var result = new List<PdfPageComposite>(pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var label = $"{i + 1} / {pages.Count}";
            // 页码居中放在页脚：先按 0.5 em 估宽再回退半宽，误差不超过一个字。
            const double fontSize = 9.0;
            var width = label.Length * fontSize * 0.5;
            var runs = new List<PdfTextRun>(page.TextRuns)
            {
                new(
                    label,
                    (PageWidth - width) / 2,
                    PageHeight - (Margin / 2),
                    fontSize,
                    width)
            };
            result.Add(page with { TextRuns = runs });
        }

        return result;
    }

    private static void WriteBlock(
        FlowCursor cursor,
        string text,
        DocumentBlockKind kind,
        bool translation)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var (fontSize, bold, italic, indent, lineHeight) = kind switch
        {
            DocumentBlockKind.Title =>
                (17.0, true, false, BodyIndent, LineHeightRatio),
            DocumentBlockKind.Heading =>
                (13.5, true, false, BodyIndent, LineHeightRatio),
            DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption
                or DocumentBlockKind.TableNote =>
                (CaptionFontSize, false, true, BodyIndent, LineHeightRatio),
            DocumentBlockKind.Quote =>
                (BodyFontSize, false, true, QuoteIndent, LineHeightRatio),
            DocumentBlockKind.Code =>
                (CodeFontSize, false, false, QuoteIndent, 1.25),
            DocumentBlockKind.Table =>
                (CodeFontSize, false, false, BodyIndent, 1.25),
            DocumentBlockKind.ListItem =>
                (BodyFontSize, false, false, QuoteIndent, LineHeightRatio),
            _ => (BodyFontSize, false, false, BodyIndent, LineHeightRatio)
        };

        var spaceAfter = translation ? 8.0 : fontSize * SpaceAfterRatio;
        cursor.Write(
            text,
            fontSize,
            bold,
            italic,
            indent,
            spaceAfter,
            lineHeight);
    }

    /// <summary>从 <c>![alt](path)</c> 里取 alt 文本，用于重排时留一行图片占位。</summary>
    internal static string ExtractImageAlt(string markdown)
    {
        var text = (markdown ?? string.Empty).Trim();
        if (!text.StartsWith("![", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var close = text.IndexOf("](", StringComparison.Ordinal);
        return close > 2 ? text[2..close] : string.Empty;
    }

    /// <summary>
    /// 逐行排版并自动分页。坐标原点左上角：<c>Top</c> 是这一行文字顶端到页顶的距离。
    /// </summary>
    private sealed class FlowCursor(
        Func<string, double, double, IReadOnlyList<string>> wrap)
    {
        private readonly List<PdfPageComposite> _pages = [];
        private List<PdfTextRun> _runs = [];
        private double _top = Margin;

        public void Write(
            string text,
            double fontSize,
            bool bold = false,
            bool italic = false,
            double indent = BodyIndent,
            double spaceAfter = 0,
            double lineHeightRatio = LineHeightRatio)
        {
            var width = Math.Max(fontSize, ContentWidth - indent);
            foreach (var line in wrap(text, fontSize, width))
            {
                var lineHeight = fontSize * lineHeightRatio;
                if (_top + lineHeight > PageHeight - Margin)
                {
                    Break();
                }

                _runs.Add(new PdfTextRun(
                    line,
                    Margin + indent,
                    _top,
                    fontSize,
                    width,
                    bold,
                    italic));
                _top += lineHeight;
            }

            _top += spaceAfter;
        }

        public IReadOnlyList<PdfPageComposite> ToPages()
        {
            Flush();
            if (_pages.Count == 0)
            {
                _pages.Add(new PdfPageComposite(1, PageWidth, PageHeight, null, [], []));
            }

            return _pages;
        }

        private void Break()
        {
            Flush();
            _top = Margin;
        }

        private void Flush()
        {
            if (_runs.Count == 0)
            {
                return;
            }

            _pages.Add(new PdfPageComposite(
                _pages.Count + 1,
                PageWidth,
                PageHeight,
                null,
                [],
                _runs));
            _runs = [];
        }
    }
}
