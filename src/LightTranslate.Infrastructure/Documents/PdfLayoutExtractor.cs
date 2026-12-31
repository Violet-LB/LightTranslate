using System.Globalization;
using System.Text;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Ocr;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;

namespace LightTranslate.Infrastructure.Documents;

/// <summary>
/// PDF → <see cref="DocumentLayout"/> 的抽取器（PdfPig）。
///
/// 坐标统一：PdfPig 的原点在页面左下角，本文件输出的一切矩形都是"原点左上角、
/// 单位 PDF 点"，转换只发生在 <see cref="ToDocumentRect"/> 一处。
///
/// 职责边界：块类型判定全部委托给 Core（<see cref="DocumentBlockClassifier"/>、
/// <see cref="DocumentCaptionPolicy"/>、<see cref="DocumentTablePolicy"/>、
/// <see cref="DocumentColumnPolicy"/>、<see cref="DocumentTextBlockBuilder"/>）；
/// 本文件只把 PDF 的绘制操作还原成它们需要的输入（词、行、表格线段、图块矩形），
/// 不自己写第二套判定。唯一例外是"整段几乎都是数学字体"这一步：字体信息只有抽取层
/// 拿得到，见 <see cref="ClassifyParagraph"/> 的注释。
/// </summary>
public static partial class PdfLayoutExtractor
{
    /// <summary>单个文档的页数上限；超过直接判为失败，避免把 UI 拖死。</summary>
    public const int MaxPages = 300;

    /// <summary>矢量路径的包围盒至少要占页面这个比例，才可能是图。</summary>
    public const double MinFigureAreaRatio = 0.015;

    /// <summary>包围盒内的文字面积占比超过这个值就判为文字块，而不是图。</summary>
    public const double MaxFigureTextCoverage = 0.12;

    /// <summary>包围盒内的字符数超过这个值就判为文字块。</summary>
    public const int MaxFigureLetters = 120;

    /// <summary>图块的最短边（点）：细线、分隔线不算图。</summary>
    public const double MinFigureSidePoints = 8;

    /// <summary>文字块与图块的重叠比例超过这个值就认为它是插图内部文字。</summary>
    public const double InsideFigureOverlapRatio = 0.8;

    /// <summary>数学字体词占比达到这个值、且总长不超限的段落判为公式块。</summary>
    public const double MathWordRatioForFormula = 0.6;

    /// <summary>判为公式块的文本长度上限。</summary>
    public const int MaxFormulaCharacters = 240;

    /// <summary>全文档没有任何词时的正文字号兜底值（纯扫描件）。</summary>
    public const double DefaultBodyFontSize = 12.0;

    /// <summary>OCR 兜底的渲染缩放（位图像素 ÷ PDF 点），2.0 即 144 DPI。</summary>
    public const double OcrRenderScale = 2.0;

    /// <summary>
    /// 抽取一篇 PDF。加密、损坏、非 PDF、超过 <see cref="MaxPages"/> 页都返回
    /// <see cref="DocumentSource.Failed"/>，不抛异常；单页解析失败只记警告并跳过该页。
    /// </summary>
    /// <param name="path">PDF 文件路径。</param>
    /// <param name="ocrService">
    /// OCR 兜底用的识别服务；null 或不可用时，无文本层的页面只记警告。
    /// </param>
    /// <param name="cancellationToken">取消令牌；取消时抛 <see cref="OperationCanceledException"/>。</param>
    public static async Task<DocumentSource> ExtractAsync(
        string path,
        IOcrService? ocrService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return DocumentSource.Failed("没有指定文件路径。");
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or
            PathTooLongException)
        {
            return DocumentSource.Failed($"文件路径无效：{exception.Message}");
        }

        if (!File.Exists(fullPath))
        {
            return DocumentSource.Failed("文件不存在或已被移动。");
        }

        long length;
        try
        {
            length = new FileInfo(fullPath).Length;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return DocumentSource.Failed($"无法读取文件信息：{exception.Message}");
        }

        if (length == 0)
        {
            return DocumentSource.Failed("文件是空的。");
        }

        if (!HasPdfHeader(fullPath))
        {
            return DocumentSource.Failed("这不是有效的 PDF 文件（缺少 %PDF- 文件头）。");
        }

        PdfDocument document;
        try
        {
            document = PdfDocument.Open(fullPath);
        }
        catch (Exception exception)
        {
            return DocumentSource.Failed(DescribeOpenFailure(exception));
        }

        using (document)
        {
            if (document.IsEncrypted)
            {
                return DocumentSource.Failed("PDF 已加密，轻译无法读取需要密码的文档。");
            }

            var pageCount = document.NumberOfPages;
            if (pageCount <= 0)
            {
                return DocumentSource.Failed("PDF 中没有可读取的页面。");
            }

            if (pageCount > MaxPages)
            {
                return DocumentSource.Failed(
                    $"PDF 共 {pageCount} 页，超过 {MaxPages} 页上限；请先拆分再打开。");
            }

            return await ExtractDocumentAsync(
                    document,
                    fullPath,
                    length,
                    ocrService,
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 字体名是否属于数学字体。覆盖 Computer Modern 数学族（CMMI 数学斜体、CMSY 符号、
    /// CMEX 大符号、CMBSY 粗体符号）、Euler（EUSM/EUFM）、MathematicalPi 与各类
    /// 名字里带 Math 的数学字体。
    /// </summary>
    public static bool IsMathFont(string? fontName)
    {
        if (string.IsNullOrWhiteSpace(fontName))
        {
            return false;
        }

        var name = fontName.Replace(" ", string.Empty);
        return Contains(name, "CMMI") ||
               Contains(name, "CMSY") ||
               Contains(name, "CMEX") ||
               Contains(name, "CMBSY") ||
               Contains(name, "EUSM") ||
               Contains(name, "EUFM") ||
               Contains(name, "MathematicalPi") ||
               Contains(name, "MathPi") ||
               Contains(name, "Math");
    }

    /// <summary>字体名是否是等宽字体。</summary>
    public static bool IsMonospaceFont(string? fontName) =>
        Contains(fontName, "Mono") ||
        Contains(fontName, "Courier") ||
        Contains(fontName, "Consol") ||
        Contains(fontName, "Typewriter") ||
        Contains(fontName, "Fixed");

    /// <summary>字体名是否是粗体。</summary>
    public static bool IsBoldFont(string? fontName) =>
        Contains(fontName, "Bold") ||
        Contains(fontName, "Black") ||
        Contains(fontName, "Heavy") ||
        Contains(fontName, "Demi") ||
        Contains(fontName, "NimbusRomNo9L-Medi") ||
        Contains(fontName, "Semibold");

    /// <summary>字体名是否是斜体。</summary>
    public static bool IsItalicFont(string? fontName) =>
        Contains(fontName, "Ital") ||
        Contains(fontName, "Oblique");

    /// <summary>
    /// 把 PdfPig 的矩形（原点左下角）换成文档坐标（原点左上角、单位点）。
    /// </summary>
    internal static ScreenRect ToDocumentRect(PdfRectangle rect, double pageHeight) =>
        ScreenRect.FromBounds(
            Math.Min(rect.Left, rect.Right),
            pageHeight - Math.Max(rect.Top, rect.Bottom),
            Math.Max(rect.Left, rect.Right),
            pageHeight - Math.Min(rect.Top, rect.Bottom));

    /// <summary>段落判定的统一入口：调用 Core 的分类器，再应用数学字体覆盖。</summary>
    internal static DocumentBlockKind ClassifyParagraph(
        int pageNumber,
        ExtractedParagraph paragraph,
        DocumentColumnLayout columns,
        IReadOnlyList<DocumentTableRegion> tables,
        IReadOnlyList<DocumentNeighbor> neighbors,
        double bodyFontSize,
        double pageWidth)
    {
        var request = new DocumentBlockClassificationRequest(
            pageNumber,
            paragraph.PlainText,
            paragraph.Rect,
            paragraph.Style,
            columns,
            tables,
            neighbors,
            bodyFontSize,
            pageWidth);

        if (AcademicParagraphs.CaptionLine(paragraph.PlainText) || paragraph.Lines.Count > 0 && AcademicParagraphs.CaptionLine(paragraph.Lines[0].Text))
        {
            if (DocumentCaptionPolicy.HasFigurePrefix(paragraph.PlainText) &&
                neighbors.Any(n=>n.Kind == DocumentBlockKind.Figure &&
                    paragraph.Rect.Top-n.Rect.Bottom is >= -1 and <= 32 &&
                    AcademicRegions.OverlapX(paragraph.Rect,n.Rect)>.65))
                return DocumentBlockKind.FigureCaption;
            if (DocumentCaptionPolicy.HasTablePrefix(paragraph.PlainText) &&
                neighbors.Any(n=>n.Kind == DocumentBlockKind.Table &&
                    n.Rect.Top-paragraph.Rect.Bottom is >= -2 and <= 44 &&
                    AcademicRegions.OverlapX(paragraph.Rect,n.Rect)>.65))
                return DocumentBlockKind.TableCaption;
        }
        var kind = DocumentBlockClassifier.Classify(request);
        if (kind is DocumentBlockKind.Table or DocumentBlockKind.Code) return kind;
        if (pageNumber == 1 && paragraph.Rect.Top <= pageWidth * .42 &&
            paragraph.Style.FontSize >= Math.Max(bodyFontSize * 1.36,14) && paragraph.PlainText.Length is >= 6 and <= 410 &&
            paragraph.Lines.Count <= 5 && !DocumentCaptionPolicy.HasFigurePrefix(paragraph.PlainText))
            return DocumentBlockKind.Title;
        if (AcademicParagraphs.IsHeading(paragraph.PlainText,paragraph.Style)) return DocumentBlockKind.Heading;
        if (AcademicParagraphs.IsAbstract(paragraph.PlainText)) return DocumentBlockKind.Abstract;
        if (AcademicParagraphs.IsKeywords(paragraph.PlainText)) return DocumentBlockKind.Keywords;
        if (kind is DocumentBlockKind.Body or DocumentBlockKind.ListItem &&
            ParagraphBoundaryPolicy.IsSection(paragraph.PlainText, paragraph.Style))
            return DocumentBlockKind.Heading;

        // Core 的分类器只能看文本与字号（见 DocumentBlockClassifier 的 ④ 注释）。
        // "整段都是数学字体"这件事只有抽取层知道，因此在 Core 判为正文时按字体占比改成
        // 公式：保留原因文案仍取 Core 的 SkipReasonFor，不在这里另写一套类型判定。
        if (kind == DocumentBlockKind.Body &&
            paragraph.MathWordRatio >= MathWordRatioForFormula &&
            paragraph.PlainText.Length <= MaxFormulaCharacters)
        {
            return DocumentBlockKind.Formula;
        }

        return kind;
    }

    private static async Task<DocumentSource> ExtractDocumentAsync(
        PdfDocument document,
        string path,
        long length,
        IOcrService? ocrService,
        CancellationToken cancellationToken)
    {
        var histogram = new FontSizeHistogram();
        var renderer = new PdfPageRenderer();
        var pages = new List<PageExtraction>();
        var warnings = new List<string>();

        for (var number = 1; number <= document.NumberOfPages; number++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Page page;
            try
            {
                page = document.GetPage(number);
            }
            catch (Exception exception)
            {
                warnings.Add(
                    $"第 {number} 页无法解析（{Describe(exception)}），已跳过。");
                pages.Add(PageExtraction.Blank(
                    new DocumentPageInfo(number, new ScreenRect(0, 0, 595, 842))
                    {
                        HasTextLayer = false
                    }));
                continue;
            }

            var pageBox = new ScreenRect(0, 0, page.Width, page.Height);
            var rotation = 0;
            try
            {
                rotation = page.Rotation.Value % 360;
            }
            catch (Exception)
            {
                rotation = 0;
            }

            if (rotation != 0)
            {
                warnings.Add(
                    $"第 {number} 页旋转了 {rotation} 度，坐标按未旋转的页面框处理，" +
                    "对照位置可能有偏移。");
            }

            PageExtraction extraction;
            try
            {
                extraction = await ExtractPageAsync(
                        page,
                        number,
                        pageBox,
                        path,
                        histogram,
                        pages.TakeLast(6).Where(p=>Math.Abs(p.Page.Width-pageBox.Width)<3).SelectMany(p=>p.Columns.Gutters).ToArray(),
                        renderer,
                        ocrService,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add(
                    $"第 {number} 页解析失败（{Describe(exception)}），已跳过该页文字。");
                extraction = PageExtraction.Blank(
                    new DocumentPageInfo(number, pageBox) { HasTextLayer = false });
            }

            pages.Add(extraction);
            warnings.AddRange(extraction.Warnings);
        }

        var bodyFontSize = histogram.Mode();
        if (bodyFontSize <= 0)
        {
            bodyFontSize = DefaultBodyFontSize;
        }

        var unresolvedWords = pages.Sum(page => page.UnresolvedWords);
        if (unresolvedWords > 0)
        {
            warnings.Add(
                $"文档中有 {unresolvedWords} 个词含无法映射的字符" +
                "（字体缺少 ToUnicode 映射），这些位置保留原文。");
        }

        var blocks = new List<DocumentBlock>();
        var readingOrder = 0;
        foreach (var page in pages)
        {
            readingOrder = AppendPageBlocks(
                blocks,
                page,
                bodyFontSize,
                readingOrder);
        }

        var layout = new DocumentLayout
        {
            Kind = DocumentKind.Pdf,
            Title = ReadTitle(document, path),
            SourcePath = path,
            SourceLength = length,
            Pages = pages.Select(page => page.Page).ToArray(),
            Blocks = blocks,
            Warnings = warnings,
            LayoutRevision = DocumentLayout.PaperRevision,
            BodyFontSize = bodyFontSize
        };

        return DocumentSource.Ok(layout);
    }

    private static async Task<PageExtraction> ExtractPageAsync(
        Page page,
        int number,
        ScreenRect pageBox,
        string path,
        FontSizeHistogram histogram,
        IReadOnlyList<ScreenRect> priorGutters,
        PdfPageRenderer renderer,
        IOcrService? ocrService,
        CancellationToken cancellationToken)
    {
        var letterValues = new List<string?>();
        var letterRects = new List<ScreenRect>();
        var rotatedLetters = 0;
        foreach (var letter in page.Letters)
        {
            // 竖排/旋转文字（arXiv 左侧的 "arXiv:..." 印章、旋转的表格）不能进横向的
            // 行聚类：它的字形框是竖长条，按基线并入正文行后既污染文本（实测正文里出现
            // "2 lu ... J"）又把整行字号顶到 20pt。这里整段跳过，像素仍在页图上。
            if (letter.TextOrientation != TextOrientation.Horizontal)
            {
                rotatedLetters++;
                continue;
            }

            letterValues.Add(letter.Value);
            letterRects.Add(ToDocumentRect(letter.GlyphRectangle, page.Height));
        }

        var mapped = PdfTextLayerProbe.CountMappedLetters(letterValues);
        if (!PdfTextLayerProbe.HasUsableTextLayer(letterValues.Count, mapped))
        {
            return await ExtractScannedPageAsync(
                    path,
                    number,
                    pageBox,
                    ocrService,
                    renderer,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var words = BuildWords(page, page.Height);
        foreach (var word in words)
        {
            histogram.Add(word.Style.FontSize);
        }

        var warnings = new List<string>();
        if (rotatedLetters > 0)
        {
            warnings.Add(
                $"第 {number} 页有 {rotatedLetters} 个竖排/旋转字符，已跳过（不翻译，像素保留）。");
        }

        // 段落聚类由 Core 的 BuildLines 全权负责（内部会自己分段与分栏）。
        // 这里额外取一次页面级 Detect 只是为了把栏缝写进 DocumentPageInfo，供 UI 参考；
        // 它返回 Single 时栏缝为空，也是合法值。
        var columns = DocumentColumnPolicy.ForPage(pageBox, words, priorGutters);
        var (paragraphs, lines) = BuildPageText(words, pageBox, number, columns);

        var (segments, vectorCandidates, outlines) =
            ReadVectorArt(page, page.Height, pageBox, letterRects);
        var regions = AcademicRegions.Detect(pageBox,lines,words,outlines);
        var protectedAreas = regions.Figures.Concat(regions.Tables).ToArray();
        if (protectedAreas.Length > 0)
        {
            // 图内文字保留在原图和原页字形层，不能混入紧邻的摘要或图注。
            var prose = words.Where(w=>!protectedAreas.Any(a=>AcademicRegions.HasCenter(a,w.Rect))).ToArray();
            (paragraphs,lines) = BuildPageText(prose,pageBox,number,columns);
        }
        var tables = DocumentTablePolicy.Detect(number, pageBox, segments, lines);

        // "表格区域"里其实常有矢量插图（框线规则命中的电路图、流程图）。若该区域紧贴一条
        // "Figure N" 图注，就按插图处理——判据来自 Core 的 DocumentCaptionPolicy，
        // 不是这里另写的几何启发式。
        var keptTables = new List<DocumentTableRegion>();
        var captionFigures = new List<ScreenRect>();
        foreach (var table in tables)
        {
            if (HasFigureCaptionNear(table.Rect, lines))
            {
                // 只有"像一块图"的区域才转成图块；整页大半的内容被表格检测误圈时
                // 不能当图（否则正文段落会因落在图块里而整段不翻译）。
                if (table.Rect.Area <= pageBox.Area * 0.2 &&
                    table.Rect.Height <= pageBox.Height * 0.35)
                {
                    captionFigures.Add(table.Rect);
                }

                continue;
            }

            keptTables.Add(table);
        }

        var anchored = CaptionRegionPolicy.Find(pageBox, segments, lines, words);
        foreach (var table in anchored.Tables)
        {
            keptTables.RemoveAll(t => table.OverlapRatio(t.Rect) > 0.65);
            keptTables.Add(new DocumentTableRegion(table, "表注、三条横线及多行单元格", number));
        }
        foreach (var plot in anchored.Plots)
            keptTables.RemoveAll(t => plot.OverlapRatio(t.Rect) > 0.65 && t.Rect.Area < plot.Area * 1.3);

        var figures = MergeFigures(
            vectorCandidates
                .Concat(ReadImageBounds(page, page.Height, pageBox, letterRects))
                .Concat(captionFigures).Concat(anchored.Plots),
            pageBox,
            keptTables,
            letterRects);
        if (protectedAreas.Length > 0)
        {
            var carried = figures.Where(f=>!protectedAreas.Any(a=>a.OverlapRatio(f)>.46));
            figures = carried.Concat(regions.Figures).ToArray();
            keptTables.RemoveAll(t=>protectedAreas.Any(a=>a.OverlapRatio(t.Rect)>.46));
            keptTables.AddRange(regions.Tables.Select(r=>new DocumentTableRegion(r,"表头与表格边界",number)));
        }
        var finalTables = ExpandTableRegions(
            keptTables
                .Where(table => !figures.Any(
                    figure => figure.OverlapRatio(table.Rect) > 0.3))
                .ToArray(),
            paragraphs);

        // 列表块通常是一个段落：整段发给模型会译成一整段，项目符号和逐行位置全丢。
        // 先按"新的项目符号行"拆成一条条列表项，再逐项翻译/回填。
        paragraphs = SplitListParagraphs(paragraphs, words, pageBox);

        // 表格区域内通常没有分段信息：表头、数据行会和上方表注粘成一整个"段落"，
        // 于是整张表被当成正文翻译成一大段数字。这里把落在表格区域内的行从段落里
        // 拆掉，只保留表注等表格外的行；表格本身由 Table 占位块原样保留。
        paragraphs = SplitTableParagraphs(paragraphs, finalTables, words, pageBox);
        paragraphs = SplitIndentedParagraphs(paragraphs, words, pageBox);
        if (number==1) paragraphs = JoinAbstract(paragraphs,words,pageBox);

        return new PageExtraction(
            new DocumentPageInfo(number, pageBox)
            {
                ColumnGutters = columns.Gutters,
                HasTextLayer = true
            },
            paragraphs,
            figures,
            finalTables,
            columns,
            words.Count(word => word.IsUnresolvedCid),
            warnings);
    }

    /// <summary>无文本层的一页：交给 OCR 兜底。</summary>
    private static async Task<PageExtraction> ExtractScannedPageAsync(
        string path,
        int number,
        ScreenRect pageBox,
        IOcrService? ocrService,
        PdfPageRenderer renderer,
        CancellationToken cancellationToken)
    {
        var pageInfo = new DocumentPageInfo(number, pageBox) { HasTextLayer = false };
        if (ocrService is null || !ocrService.Status.IsAvailable)
        {
            return new PageExtraction(
                pageInfo,
                [],
                [],
                [],
                DocumentColumnLayout.Single,
                0,
                [$"第 {number} 页没有可用的文本层，OCR 引擎不可用，该页只显示原图。"]);
        }

        var result = await OcrLayoutExtractor
            .ExtractAsync(
                path,
                number,
                pageBox,
                ocrService,
                renderer,
                cancellationToken)
            .ConfigureAwait(false);

        var warnings = new List<string>();
        if (result.Paragraphs.Count > 0)
        {
            warnings.Add($"第 {number} 页没有可用的文本层，已用 OCR 兜底识别。");
        }

        if (result.Warning.Length > 0)
        {
            warnings.Add(result.Warning);
        }

        return new PageExtraction(
            pageInfo,
            result.Paragraphs,
            [],
            [],
            DocumentColumnLayout.Single,
            0,
            warnings);
    }

    /// <summary>
    /// 图注上方的图内小字标签（流程图/坐标轴/图例）常被版面模型当正文。
    /// 判据：字号明显小于正文，且位于同页某条 "Figure N" 图注上方 320pt 内、横向重叠。
    /// </summary>
    private static bool IsSmallFigureLabel(
        ExtractedParagraph paragraph,
        IReadOnlyList<ExtractedParagraph> paragraphs,
        double bodyFontSize)
    {
        var fontSize = paragraph.Style.FontSize;
        if (fontSize <= 0 || fontSize >= bodyFontSize * 0.78)
        {
            return false;
        }

        foreach (var caption in paragraphs)
        {
            var text = caption.PlainText.TrimStart();
            if (!(text.StartsWith("Figure ", StringComparison.OrdinalIgnoreCase) ||
                    text.StartsWith("Fig. ", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var above = caption.Rect.Top - paragraph.Rect.Bottom;
            if (above < -2 || above > 320)
            {
                continue;
            }

            var overlap = Math.Min(caption.Rect.Right, paragraph.Rect.Right) -
                Math.Max(caption.Rect.Left, paragraph.Rect.Left);
            if (overlap >= Math.Min(caption.Rect.Width, paragraph.Rect.Width) * 0.5)
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeDisplayFormula(ExtractedParagraph paragraph)
    {
        var text = paragraph.PlainText.TrimStart();
        if (text.StartsWith("$$", StringComparison.Ordinal))
        {
            return true;
        }

        return paragraph.Lines.Count <= 3 &&
            (paragraph.MathWordRatio >= 0.4 ||
                (paragraph.MathWordRatio >= 0.25 && text.Contains('=', StringComparison.Ordinal)));
    }

    private static bool IsDenseTableParagraph(
        ExtractedParagraph paragraph,
        double bodyFontSize)
    {
        // 大号密集小字块：Table 2 这种整页宽表常被版面模型漏掉，但它在几何上
        // 又高又窄（字号明显小于正文），直接按表格保留，避免整表被翻译。
        if (paragraph.Rect.Height >= 180 &&
            paragraph.Style.FontSize > 0 &&
            paragraph.Style.FontSize < bodyFontSize * 0.92)
        {
            return true;
        }

        if (paragraph.Lines.Count < 5)
        {
            return false;
        }

        // 表格的典型结构不是"每行很多数字"，而是每行有多个被大空隙分开的列。
        var columnarLines = paragraph.Lines.Count(HasWideColumnGap);
        if (columnarLines < paragraph.Lines.Count * 0.5)
        {
            return false;
        }

        return paragraph.Style.FontSize < bodyFontSize * 0.95 ||
            paragraph.Lines.Count >= 8;
    }

    private static bool HasWideColumnGap(DocumentTextLine line)
    {
        if (line.WordRects.Count < 3)
        {
            return false;
        }

        var ordered = line.WordRects
            .OrderBy(rect => rect.Left)
            .ToArray();
        for (var i = 1; i < ordered.Length; i++)
        {
            if (ordered[i].Left - ordered[i - 1].Right >= 8)
            {
                return true;
            }
        }

        return false;
    }

    private static int CountNumericTokens(string text)
    {
        var count = 0;
        foreach (var word in text.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (double.TryParse(
                    word.Trim('%', '(', ')', ',', '×', 'x'),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out _) ||
                word.Count(char.IsDigit) >= 2)
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>把一页的段落、图块、表格区域排成阅读顺序并生成块。</summary>
    private static int AppendPageBlocks(
        List<DocumentBlock> blocks,
        PageExtraction page,
        double bodyFontSize,
        int readingOrder)
    {
        var neighbors = page.Figures
            .Select(rect => new DocumentNeighbor(DocumentBlockKind.Figure, rect))
            .Concat(page.Tables.Select(
                table => new DocumentNeighbor(DocumentBlockKind.Table, table.Rect)))
            .ToArray();

        var items = new List<PageItem>();
        foreach (var paragraph in page.Paragraphs)
        {
            var kind = ClassifyParagraph(
                page.Page.PageNumber,
                paragraph,
                page.Columns,
                page.Tables,
                neighbors,
                bodyFontSize,
                page.Page.Width);

            // 公式/表格的兜底：版面检测漏掉的大表格、独立公式块，按内容特征补判。
            if (kind == DocumentBlockKind.Body && LooksLikeDisplayFormula(paragraph))
            {
                kind = DocumentBlockKind.Formula;
            }
            else if (kind == DocumentBlockKind.Body &&
                paragraph.Rect.Width > page.Page.Width * 0.45 &&
                paragraph.Rect.Width < page.Page.Width * 0.70 &&
                IsDenseTableParagraph(paragraph, bodyFontSize))
            {
                kind = DocumentBlockKind.Table;
            }

            // 图注上方的图内小字标签：不翻译，否则流程图/图表里的文字会被中文覆盖。
            if (kind != DocumentBlockKind.Table &&
                kind != DocumentBlockKind.FigureCaption &&
                paragraph.Rect.Top > page.Page.Height * .055 &&
                IsSmallFigureLabel(paragraph, page.Paragraphs, bodyFontSize))
            {
                kind = DocumentBlockKind.Figure;
            }

            // Core 的分类器只有"文字落在表格区域内 → Table"这条包含规则，没有图块版本。
            // 图块内部的文字是插图自身的标注（坐标轴、图例、电路标签），按"图片不翻译"
            // 整块跳过，否则译文的遮盖会压在插图上。
            if (kind != DocumentBlockKind.Table &&
                IsInsideFigure(paragraph.Rect, page.Figures))
            {
                kind = DocumentBlockKind.Figure;
            }

            items.Add(new PageItem(
                paragraph.Rect,
                paragraph.ReadingGroup,
                paragraph,
                kind));
        }

        foreach (var figure in page.Figures)
        {
            items.Add(new PageItem(
                figure,
                PlacedObject(figure, page.Paragraphs, true),
                null,
                DocumentBlockKind.Figure));
        }

        foreach (var table in page.Tables)
        {
            items.Add(new PageItem(
                table.Rect,
                PlacedObject(table.Rect, page.Paragraphs, false),
                null,
                DocumentBlockKind.Table));
        }

        if (page.Page.PageNumber == 1) OrganizeFrontPage(items, page.Page.MediaBox, bodyFontSize);
        var ordered = items
            .OrderBy(item => item.Order)
            .ThenBy(item => item.Rect.Top)
            .ThenBy(item => item.Rect.Left)
            .ToArray();

        var index = 0;
        foreach (var item in ordered)
        {
            var kind = item.Kind;
            var text = item.Paragraph is null
                ? string.Empty
                : kind == DocumentBlockKind.Formula
                    ? item.Paragraph.PlainText
                    : item.Paragraph.Text;
            var skipped = DocumentBlockClassifier.IsSkipped(kind);

            blocks.Add(new DocumentBlock
            {
                Id = $"p{page.Page.PageNumber}-b{index}",
                PageNumber = page.Page.PageNumber,
                Rect = item.Rect,
                Kind = kind,
                Text = text,
                Style = item.Paragraph?.Style ?? DocumentBlockStyle.Empty,
                ReadingOrder = readingOrder,
                Spans = kind == DocumentBlockKind.Formula
                    ? []
                    : item.Paragraph?.Spans ?? [],
                SourceHash = DocumentBlock.ComputeSourceHash(
                    text,
                    kind,
                    readingOrder),
                Status = skipped
                    ? DocumentBlockStatus.Skipped
                    : DocumentBlockStatus.Pending,
                SkipReason = skipped
                    ? DocumentBlockClassifier.SkipReasonFor(kind)
                    : string.Empty
            });

            index++;
            readingOrder++;
        }

        return readingOrder;
    }

    /// <summary>
    /// 把一页的词聚成段落。分段（通栏/分栏）与栏内聚类全部由 Core 负责：
    /// <see cref="DocumentTextBlockBuilder.BuildLines"/> 内部先
    /// <see cref="DocumentColumnPolicy.DetectBands"/> 再按栏聚类，返回的分组已经是
    /// "先栏后行"的阅读顺序；这里只按 ParagraphIndex 把行拼成段落。
    /// </summary>
    private static (
        IReadOnlyList<ExtractedParagraph> Paragraphs,
        IReadOnlyList<DocumentTextLine> Lines) BuildPageText(
        IReadOnlyList<DocumentWord> words,
        ScreenRect pageBox,
        int pageNumber, DocumentColumnLayout columns)
    {
        var paragraphs = new List<ExtractedParagraph>();
        var allLines = new List<DocumentTextLine>();
        if (words.Count == 0)
        {
            return (paragraphs, allLines);
        }

        var groups = DocumentTextBlockBuilder.BuildLines(
            new DocumentLineRequest(
                pageNumber,
                pageBox,
                words,
                columns));

        var cursor = 0;
        while (cursor < groups.Count)
        {
            var paragraphIndex = groups[cursor].ParagraphIndex;
            var lines = new List<DocumentTextLine>();
            while (cursor < groups.Count &&
                   groups[cursor].ParagraphIndex == paragraphIndex)
            {
                lines.Add(groups[cursor].Line);
                cursor++;
            }

            allLines.AddRange(lines);
            foreach (var part in AcademicParagraphs.Separate(lines, pageBox).SelectMany(DisplayEquationPolicy.Separate))
            {
                // 通栏图注最后一行常只占左半栏，不能切成正文。
                if (paragraphs.LastOrDefault() is { } prev && prev.Rect.Width > pageBox.Width*.56 &&
                    AcademicParagraphs.CaptionLine(prev.PlainText) && part[0].Rect.Top-prev.Rect.Bottom is >= -1 and <= 6 &&
                    Math.Abs(part[0].Style.FontSize-prev.Style.FontSize)<.6 &&
                    Math.Abs(part[0].Rect.Left-prev.Rect.Left)<7 && !AcademicParagraphs.CaptionLine(part[0].Text) &&
                    !AcademicParagraphs.IsHeading(part[0].Text,part[0].Style))
                {
                    paragraphs[^1] = BuildParagraph([..prev.Lines,..part],words,pageBox,prev.ReadingGroup);
                    continue;
                }
                paragraphs.Add(BuildParagraph(part, words, pageBox, paragraphs.Count));
            }
        }

        return (paragraphs, allLines);
    }

    /// <summary>
    /// 表格检测常把表底的总计行留在区域外，结果那一行会被当正文翻译进表格里。
    /// 把紧贴在表格下方、文字以数字为主的行并进表格区域。
    /// </summary>
    private static IReadOnlyList<DocumentTableRegion> ExpandTableRegions(
        IReadOnlyList<DocumentTableRegion> tables,
        IReadOnlyList<ExtractedParagraph> paragraphs)
    {
        if (tables.Count == 0)
        {
            return tables;
        }

        var result = new List<DocumentTableRegion>(tables.Count);
        foreach (var table in tables)
        {
            var bottom = table.Rect.Bottom;
            foreach (var paragraph in paragraphs)
            {
                if (paragraph.Rect.Top < table.Rect.Top - 2 ||
                    paragraph.Rect.Top > bottom + 34 ||
                    paragraph.Rect.Top < table.Rect.Bottom - 2 ||
                    paragraph.Rect.Right <= table.Rect.Left ||
                    paragraph.Rect.Left >= table.Rect.Right ||
                    !IsTabularRowText(paragraph.Text))
                {
                    continue;
                }

                var overlap = Math.Min(paragraph.Rect.Right, table.Rect.Right) -
                    Math.Max(paragraph.Rect.Left, table.Rect.Left);
                if (overlap < paragraph.Rect.Width * 0.5)
                {
                    continue;
                }

                bottom = Math.Max(bottom, paragraph.Rect.Bottom);
            }

            result.Add(bottom > table.Rect.Bottom + 2
                ? table with
                {
                    Rect = ScreenRect.FromBounds(
                        table.Rect.Left,
                        table.Rect.Top,
                        table.Rect.Right,
                        bottom)
                }
                : table);
        }

        return result;
    }

    private static bool IsTabularRowText(string text)
    {
        var words = text.Split(
            (char[]?)null,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0 || words.Length > 12)
        {
            return false;
        }

        var numeric = words.Count(word =>
            double.TryParse(
                word.Trim('%', '(', ')', ',', '×', 'x'),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out _) ||
            word.Count(char.IsDigit) >= 2);
        return numeric >= 2;
    }

    /// <summary>把含多个项目符号的列表段落拆成一条条列表项。</summary>
    private static IReadOnlyList<ExtractedParagraph> SplitListParagraphs(
        IReadOnlyList<ExtractedParagraph> paragraphs,
        IReadOnlyList<DocumentWord> words,
        ScreenRect pageBox)
    {
        var result = new List<ExtractedParagraph>(paragraphs.Count);
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Lines.Count <= 1 ||
                !paragraph.Lines.Any(line => IsBulletLine(line.Text)))
            {
                result.Add(paragraph);
                continue;
            }

            var groups = new List<List<DocumentTextLine>>();
            var current = new List<DocumentTextLine>();
            foreach (var line in paragraph.Lines)
            {
                if (current.Count > 0 && IsBulletLine(line.Text))
                {
                    groups.Add(current);
                    current = [];
                }

                current.Add(line);
            }

            if (current.Count > 0)
            {
                groups.Add(current);
            }

            if (groups.Count <= 1)
            {
                result.Add(paragraph);
                continue;
            }

            foreach (var group in groups)
            {
                result.Add(BuildParagraph(group, words, pageBox, result.Count));
            }
        }

        return result;
    }

    private static bool IsBulletLine(string text)
    {
        var value = text.TrimStart();
        if (value.Length == 0)
        {
            return false;
        }

        if ("•·▪◦*–—-".Contains(value[0], StringComparison.Ordinal))
        {
            return true;
        }

        var digits = 0;
        while (digits < value.Length && digits < 2 && char.IsDigit(value[digits]))
        {
            digits++;
        }

        // 必须是"1. " / "1) " 这种列表标记；"1.5-7B. The highest..." 的 1. 是小数，
        // 不能当成新列表项，否则表注第二行会被拆成正文。
        return digits > 0 &&
            digits + 1 < value.Length &&
            value[digits] is '.' or ')' &&
            char.IsWhiteSpace(value[digits + 1]);
    }

    /// <summary>
    /// 把落在表格区域内的文本行从段落里拆出去：表格本身用 Table 占位块原样保留，
    /// 表注留在表格外正常翻译。否则表头/数据行会和表注粘成一整段，被当成正文译成
    /// 一大串数字（MMSPEC 的 Table 3 就是这样坏掉的）。
    /// </summary>
    private static IReadOnlyList<ExtractedParagraph> SplitTableParagraphs(
        IReadOnlyList<ExtractedParagraph> paragraphs,
        IReadOnlyList<DocumentTableRegion> tables,
        IReadOnlyList<DocumentWord> words,
        ScreenRect pageBox)
    {
        if (tables.Count == 0)
        {
            return paragraphs;
        }

        var result = new List<ExtractedParagraph>(paragraphs.Count);
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Lines.Count == 0)
            {
                result.Add(paragraph);
                continue;
            }

            var outside = new List<DocumentTextLine>();
            foreach (var line in paragraph.Lines)
            {
                var inTable = tables.Any(table =>
                    table.Rect.Contains(line.Rect) ||
                    table.Rect.OverlapRatio(line.Rect) >= 0.8);
                if (inTable)
                {
                    if (outside.Count > 0)
                    {
                        result.Add(BuildParagraph(outside, words, pageBox, result.Count));
                        outside = [];
                    }

                    continue;
                }

                outside.Add(line);
            }

            if (outside.Count > 0)
            {
                result.Add(BuildParagraph(outside, words, pageBox, result.Count));
            }
        }

        return result;
    }

    private static IReadOnlyList<ExtractedParagraph> SplitIndentedParagraphs(
        IReadOnlyList<ExtractedParagraph> paragraphs, IReadOnlyList<DocumentWord> words, ScreenRect pageBox)
    {
        var output = new List<ExtractedParagraph>(paragraphs.Count);
        foreach (var paragraph in paragraphs)
        {
            var starts = ParagraphBoundaryPolicy.Starts(paragraph.Lines);
            if (starts.Count == 0)
            {
                output.Add(paragraph with { ReadingGroup = output.Count });
                continue;
            }
            var from = 0;
            foreach (var until in starts.Append(paragraph.Lines.Count))
            {
                var lines = paragraph.Lines.Skip(from).Take(until - from).ToArray();
                output.Add(BuildParagraph(lines, words, pageBox, output.Count));
                from = until;
            }
        }
        return output;
    }

    private static ExtractedParagraph BuildParagraph(
        IReadOnlyList<DocumentTextLine> lines,
        IReadOnlyList<DocumentWord> pageWords,
        ScreenRect pageBox,
        int readingGroup)
    {
        var plain = DocumentTextBlockBuilder.BuildParagraphText(
            lines.Select(line => line.Text).ToArray());

        var orderedLines = lines
            .OrderBy(line => line.Rect.Top)
            .ThenBy(line => line.Rect.Left)
            .ToArray();
        var rect = orderedLines[0].Rect;
        foreach (var orderedLine in orderedLines.Skip(1))
        {
            rect = rect.Union(orderedLine.Rect);
        }

        // 把原文的"首行缩进"和"行距"一起量出来交给回填层：只保留字号会把
        // 正文排成顶格、行距过大的样子，不再是原论文的排版。
        var fontSize = DominantFontSize(lines);
        var firstLineIndent = Math.Max(
            0,
            orderedLines[0].Rect.Left - rect.Left);
        var style = new DocumentBlockStyle(
            fontSize,
            lines.Count(line => line.Style.Bold) * 2 > lines.Count,
            lines.Count(line => line.Style.Italic) * 2 > lines.Count,
            lines.Count(line => line.Style.Monospace) * 2 > lines.Count,
            IsCenteredParagraph(orderedLines, rect, pageBox),
            DominantFontName(lines),
            0,
            firstLineIndent,
            EstimateLineSpacingRatio(orderedLines, fontSize));

        var words = pageWords
            .Where(word => rect.Contains(word.Rect, 0.5))
            .OrderBy(word => word.Rect.Top)
            .ThenBy(word => word.Rect.Left)
            .ToArray();

        var spans = BuildSpans(plain, words, out var text);
        var mathRatio = words.Length == 0
            ? 0
            : (double)words.Count(word => word.IsMathFont) / words.Length;

        return new ExtractedParagraph(
            text,
            plain,
            rect,
            style,
            spans,
            mathRatio,
            readingGroup,
            lines.ToArray());
    }

    /// <summary>
    /// 图块/表格占位块在阅读顺序里的位置：紧跟在它上方最后一个段落之后。
    /// 它们都是 Skipped 块，位置只影响列表顺序，不影响翻译与遮盖。
    /// </summary>
    private static double PlaceholderOrder(
        ScreenRect rect,
        IReadOnlyList<ExtractedParagraph> paragraphs)
    {
        var order = -0.5;
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.Rect.Top <= rect.Top + 0.5 &&
                paragraph.ReadingGroup + 0.5 > order)
            {
                order = paragraph.ReadingGroup + 0.5;
            }
        }

        return order;
    }

    /// <summary>文字是否落在图块内部（大部分被图块覆盖也算）。</summary>
    private static bool IsInsideFigure(
        ScreenRect rect,
        IReadOnlyList<ScreenRect> figures) =>
        figures.Any(figure =>
        {
            if (figure.Contains(rect, 0.5))
            {
                return true;
            }

            // 必须用"段落被图块覆盖的比例"，不能用 OverlapRatio（它的分母取较小面积）：
            // 段落里嵌着一个小图时，交集/图面积=1，会把整段正文误判成插图内部文字。
            var width = Math.Min(figure.Right, rect.Right) - Math.Max(figure.Left, rect.Left);
            var height = Math.Min(figure.Bottom, rect.Bottom) - Math.Max(figure.Top, rect.Top);
            return width > 0 && height > 0 &&
                (width * height) / rect.Area >= InsideFigureOverlapRatio;
        });

    /// <summary>
    /// 该区域是否紧贴一条图注。用 Core 的 <see cref="DocumentCaptionPolicy"/> 判定：
    /// 把区域当成"图"邻居，若某一行因此被判为 <see cref="DocumentBlockKind.FigureCaption"/>，
    /// 就说明这条区域更可能是插图而不是表格。
    ///
    /// <c>bodyFontSize</c> 传 null：全文档众数字号要等所有页抽完才知道，而图注前缀 +
    /// 相邻性判定不依赖它（它只用于给"字号偏大"的图注加一条备注）。
    /// </summary>
    private static bool HasFigureCaptionNear(
        ScreenRect rect,
        IReadOnlyList<DocumentTextLine> lines)
    {
        var neighbor = new DocumentNeighbor(DocumentBlockKind.Figure, rect);
        foreach (var line in lines)
        {
            if (line.Text.Length == 0 || line.Rect.Width <= 0)
            {
                continue;
            }

            var verdict = DocumentCaptionPolicy.Classify(
                line.Text,
                line.Rect,
                line.Style.FontSize,
                bodyFontSize: null,
                [neighbor]);
            if (verdict.IsCaption &&
                verdict.Kind == DocumentBlockKind.FigureCaption)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// 生成块内定位片段：行内公式与不可解析片段按原坐标保留。
    /// 公式在文本里就地替换成 <c>$…$</c>（模型已知的约定，回填时按原样绘制），
    /// 由于文本由 Core 的 <see cref="DocumentTextBlockBuilder"/> 拼出，这里只做
    /// "按词的原文定位"这一步；定位不到的词直接放弃片段，不影响段落文本。
    /// </summary>
    private static IReadOnlyList<DocumentTextSpan> BuildSpans(
        string plain,
        IReadOnlyList<DocumentWord> words,
        out string text)
    {
        var spans = new List<DocumentTextSpan>();
        if (plain.Length == 0 || words.Count == 0)
        {
            text = plain;
            return spans;
        }

        var builder = new StringBuilder(plain.Length);
        var cursor = 0;
        for (var wordIndex = 0; wordIndex < words.Count; wordIndex++)
        {
            var word = words[wordIndex];
            if (word.Text.Length == 0)
            {
                continue;
            }

            var index = plain.IndexOf(word.Text, cursor, StringComparison.Ordinal);
            if (index < 0)
            {
                continue;
            }

            builder.Append(plain, cursor, index - cursor);
            // 数学字体只是字体切换：紧贴前后文字的单字母（如 "S"pecifically 的 S）
            // 不是公式，不能包成 $…$ 把单词拆开。
            var glued = IsGluedToText(words, wordIndex);
            if (word.IsMathFont && !word.IsUnresolvedCid && !glued)
            {
                builder.Append('$').Append(word.Text).Append('$');
                spans.Add(new DocumentTextSpan(
                    word.Text,
                    word.Rect,
                    DocumentSpanKind.InlineFormula));
            }
            else
            {
                builder.Append(word.Text);
                if (word.IsUnresolvedCid)
                {
                    spans.Add(new DocumentTextSpan(
                        word.Text,
                        word.Rect,
                        DocumentSpanKind.Unresolved));
                }
            }

            cursor = index + word.Text.Length;
        }

        builder.Append(plain, cursor, plain.Length - cursor);
        text = builder.ToString();
        return spans;
    }

    /// <summary>把 PdfPig 的词换成 <see cref="DocumentWord"/>（含字体与 CID 判定）。</summary>
    private static bool IsGluedToText(IReadOnlyList<DocumentWord> words, int index)
    {
        if (index > 0 &&
            words[index].Rect.Left - words[index - 1].Rect.Right < 1.0)
        {
            return true;
        }

        return index + 1 < words.Count &&
            words[index + 1].Rect.Left - words[index].Rect.Right < 1.0;
    }

    private static IReadOnlyList<DocumentWord> BuildWords(
        Page page,
        double pageHeight,
        Action<Word, ScreenRect>? capture = null)
    {
        var words = new List<DocumentWord>();
        foreach (var word in page.GetWords())
        {
            var text = word.Text ?? string.Empty;
            if (text.Trim().Length == 0)
            {
                continue;
            }

            var letters = word.Letters;
            if (letters.Count > 0 &&
                letters.Count(letter =>
                    letter.TextOrientation != TextOrientation.Horizontal) * 2 >
                letters.Count)
            {
                // 竖排/旋转词：不进横向行聚类，理由见 ExtractPageAsync 的注释。
                continue;
            }

            var rect = ToDocumentRect(word.BoundingBox, pageHeight);
            if (rect.Width <= 0 || rect.Height <= 0 || rect.CenterX < 0 || rect.CenterX > page.Width ||
                rect.CenterY < 0 || rect.CenterY > pageHeight)
            {
                continue;
            }

            var bold = 0;
            var italic = 0;
            var monospace = 0;
            var unresolved = 0;
            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var sizes = new Dictionary<double, int>();
            foreach (var letter in letters)
            {
                if (double.IsFinite(letter.PointSize) && letter.PointSize > 0)
                {
                    var size = Math.Round(letter.PointSize, 1);
                    sizes[size] = sizes.TryGetValue(size, out var seen)
                        ? seen + 1
                        : 1;
                }

                var name = letter.FontName ?? string.Empty;
                if (name.Length > 0)
                {
                    names[name] = names.TryGetValue(name, out var count)
                        ? count + 1
                        : 1;
                }

                if (IsBoldFont(name))
                {
                    bold++;
                }

                if (IsItalicFont(name))
                {
                    italic++;
                }

                if (IsMonospaceFont(name))
                {
                    monospace++;
                }

                if (PdfTextLayerProbe.IsUnresolvedCid(letter.Value))
                {
                    unresolved++;
                }
            }

            var total = Math.Max(1, letters.Count);
            // 取该词字号的众数而不是最大值：上下标与行内公式会让个别字母更大，
            // 用最大值会把正文行顶成"标题字号"（实测 arXiv 摘要里含 QND 的一行被误判标题）。
            var fontSize = sizes.Count == 0
                ? 0
                : sizes
                    .OrderByDescending(pair => pair.Value)
                    .ThenByDescending(pair => pair.Key)
                    .First()
                    .Key;
            var fontName = names.Count == 0
                ? word.FontName ?? string.Empty
                : names
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .First()
                    .Key;
            if (fontSize <= 0)
            {
                fontSize = Math.Max(1, rect.Height * 0.75);
            }

            capture?.Invoke(word,rect);
            words.Add(new DocumentWord(
                text,
                rect,
                new DocumentBlockStyle(
                    fontSize,
                    bold * 2 > total,
                    italic * 2 > total,
                    monospace * 2 > total,
                    Centered: false,
                    FontName: fontName),
                IsMathFont(fontName),
                unresolved > 0));
        }

        return words;
    }

    /// <summary>读出矢量绘制：表格框线用线段，图块用路径包围盒。</summary>
    private static (
        IReadOnlyList<DocumentSegment> Segments,
        IReadOnlyList<ScreenRect> FigureCandidates,
        IReadOnlyList<ScreenRect> Outlines) ReadVectorArt(
        Page page,
        double pageHeight,
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> letterRects)
    {
        var segments = new List<DocumentSegment>();
        var candidates = new List<ScreenRect>();
        var outlines = new List<ScreenRect>();

        IReadOnlyList<UglyToad.PdfPig.Graphics.PdfPath> paths;
        try
        {
            paths = page.ExperimentalAccess.Paths;
        }
        catch (Exception)
        {
            return (segments, candidates, outlines);
        }

        foreach (var path in paths)
        {
            foreach (var subpath in path)
            {
                foreach (var command in subpath.Commands)
                {
                    if (command is PdfSubpath.Line line)
                    {
                        segments.Add(new DocumentSegment(
                            line.From.X,
                            pageHeight - line.From.Y,
                            line.To.X,
                            pageHeight - line.To.Y));
                    }
                }
            }

            if (path.GetBoundingRectangle() is not { } bounds)
            {
                continue;
            }

            var rect = ToDocumentRect(bounds, pageHeight);
            if (rect.Width >= pageBox.Width * .17) outlines.Add(rect);
            if (IsFigureCandidate(rect, pageBox, letterRects))
            {
                candidates.Add(rect);
            }
        }

        return (segments, candidates, outlines);
    }

    /// <summary>
    /// 矢量包围盒是否是图块。
    ///
    /// 关键判据不是"存在图像 XObject"：很多论文插图是矢量路径 + 少量文字（PDFMathTranslate
    /// 的夹具就是这种，<c>GetImages()</c> 返回 0），所以这里用"足够大 + 区域内文字极少"判定。
    /// </summary>
    private static bool IsFigureCandidate(
        ScreenRect rect,
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> letterRects)
    {
        if (rect.IsEmpty || pageBox.Area <= 0)
        {
            return false;
        }

        if (rect.Area < pageBox.Area * MinFigureAreaRatio)
        {
            return false;
        }

        if (Math.Min(rect.Width, rect.Height) < MinFigureSidePoints)
        {
            return false;
        }

        // 整页背景框不是图。
        if (rect.Width >= pageBox.Width * 0.985 &&
            rect.Height >= pageBox.Height * 0.985)
        {
            return false;
        }

        var letters = 0;
        var letterArea = 0.0;
        foreach (var letter in letterRects)
        {
            if (!rect.Contains(letter, 0.5))
            {
                continue;
            }

            letters++;
            if (letters > MaxFigureLetters)
            {
                return false;
            }

            letterArea += letter.Area;
        }

        return letterArea / rect.Area <= MaxFigureTextCoverage;
    }

    /// <summary>
    /// 图像 XObject 的边界。判据与矢量图一致：满页的扫描底图（文字层覆盖在上面）
    /// 不该被当成插图，否则整页都会被算成"不可遮盖的保留区"。
    /// </summary>
    private static IReadOnlyList<ScreenRect> ReadImageBounds(
        Page page,
        double pageHeight,
        ScreenRect pageBox,
        IReadOnlyList<ScreenRect> letterRects)
    {
        var result = new List<ScreenRect>();
        try
        {
            foreach (var image in page.GetImages())
            {
                var rect = ToDocumentRect(image.Bounds, pageHeight);
                if (IsFigureCandidate(rect, pageBox, letterRects))
                {
                    result.Add(rect);
                }
            }
        }
        catch (Exception)
        {
            // 个别 PDF 的图像 XObject 解析会抛异常；文字层不受影响，忽略即可。
        }

        return result;
    }

    /// <summary>合并互相靠近的图块候选，并剔除与表格区域重叠的（表格优先）。</summary>
    private static IReadOnlyList<ScreenRect> MergeFigures(
        IEnumerable<ScreenRect> candidates,
        ScreenRect pageBox,
        IReadOnlyList<DocumentTableRegion> tables,
        IReadOnlyList<ScreenRect> letterRects)
    {
        var pending = candidates.ToList();
        var merged = new List<ScreenRect>();
        while (pending.Count > 0)
        {
            var seed = pending[0];
            pending.RemoveAt(0);

            bool changed;
            do
            {
                changed = false;
                for (var i = pending.Count - 1; i >= 0; i--)
                {
                    if (!seed.Inflate(4).IntersectsWith(pending[i]))
                    {
                        continue;
                    }

                    // 合并后的外接矩形可能把正文段落圈进来（图块分散在正文两侧时
                    // 尤其明显）。合并前后都按"文字覆盖率/字母数"复核，宁可保留两个
                    // 小图块，也不要把正文吞成图片。
                    var union = seed.Union(pending[i]);
                    if (!IsFigureCandidate(union, pageBox, letterRects))
                    {
                        continue;
                    }

                    seed = union;
                    pending.RemoveAt(i);
                    changed = true;
                }
            }
            while (changed);

            merged.Add(seed);
        }

        return merged
            .Where(rect =>
                rect.Width >= MinFigureSidePoints &&
                rect.Height >= MinFigureSidePoints)
            .Where(rect =>
                rect.Width < pageBox.Width * 0.985 ||
                rect.Height < pageBox.Height * 0.985)
            .Where(rect => IsFigureCandidate(rect, pageBox, letterRects))
            .Where(rect => !tables.Any(
                table => table.Rect.OverlapRatio(rect) > 0.3))
            .ToArray();
    }

    /// <summary>
    /// 段落是否居中。只看块矩形中心会把"占满版心的两端对齐段落"误判成居中
    /// （摘要、通栏正文的矩形中心天然接近页心）；多行时要求**各行左缘不齐、
    /// 各行中心对齐**才算居中，左对齐/两端对齐的行左缘是一致的。
    /// 单行块只能退回矩形中心判断（此时居中与左对齐在几何上不可区分）。
    /// </summary>
    private static bool IsCenteredParagraph(
        IReadOnlyList<DocumentTextLine> lines,
        ScreenRect rect,
        ScreenRect pageBox)
    {
        if (lines.Count <= 1)
        {
            return IsCentered(rect, pageBox);
        }

        var lefts = lines.Select(line => line.Rect.Left).ToArray();
        var centers = lines.Select(line => line.Rect.CenterX).ToArray();
        var leftSpread = lefts.Max() - lefts.Min();
        var centerSpread = centers.Max() - centers.Min();
        return centerSpread <= 1.5 && leftSpread > 1.5;
    }

    private static bool IsCentered(ScreenRect rect, ScreenRect pageBox) =>
        pageBox.Width > 0 &&
        rect.Width < pageBox.Width * 0.8 &&
        Math.Abs(rect.CenterX - pageBox.CenterX) <= pageBox.Width * 0.05;

    /// <summary>
    /// 段落的代表字号：取各行字号的众数（并列取大）。
    ///
    /// 取众数而不是最大值：行内公式与上下标会让个别行字号偏大，用最大值会把含公式的
    /// 正文段顶成"标题字号"（实测 arXiv 摘要里含 QND 的那行被 Core 判成 Heading）。
    /// 单行段落的行为与最大值一致。
    /// </summary>
    /// <summary>
    /// 用相邻行的上沿间距估计原文行距 ÷ 字号。少于两行、或遇到图注那种
    /// 行内上下标导致间距异常时返回 0（未知），回填层会退回默认行距。
    /// </summary>
    private static double EstimateLineSpacingRatio(
        IReadOnlyList<DocumentTextLine> lines,
        double fontSize)
    {
        if (fontSize <= 0 || lines.Count < 2)
        {
            return 0;
        }

        var pitches = new List<double>(lines.Count - 1);
        for (var i = 1; i < lines.Count; i++)
        {
            var pitch = lines[i].Rect.Top - lines[i - 1].Rect.Top;
            if (pitch > fontSize * 0.6 && pitch < fontSize * 3)
            {
                pitches.Add(pitch);
            }
        }

        if (pitches.Count == 0)
        {
            return 0;
        }

        pitches.Sort();
        var ratio = pitches[pitches.Count / 2] / fontSize;
        return ratio is >= 1.0 and <= 2.2
            ? Math.Round(ratio, 2)
            : 0;
    }

    private static double DominantFontSize(IReadOnlyList<DocumentTextLine> lines)
    {
        var sizes = new Dictionary<double, int>();
        foreach (var line in lines)
        {
            var size = Math.Round(line.Style.FontSize, 1);
            sizes[size] = sizes.TryGetValue(size, out var count) ? count + 1 : 1;
        }

        return sizes.Count == 0
            ? 0
            : sizes
                .OrderByDescending(pair => pair.Value)
                .ThenByDescending(pair => pair.Key)
                .First()
                .Key;
    }

    private static string DominantFontName(IReadOnlyList<DocumentTextLine> lines) =>
        lines
            .Select(line => line.Style.FontName)
            .Where(name => !string.IsNullOrEmpty(name))
            .GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(group => group.Count())
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .Select(group => group.Key)
            .FirstOrDefault() ?? string.Empty;

    private static bool Contains(string? value, string token) =>
        !string.IsNullOrEmpty(value) &&
        value.Contains(token, StringComparison.OrdinalIgnoreCase);

    private static bool HasPdfHeader(string path)
    {
        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var buffer = new byte[1024];
            var read = stream.Read(buffer, 0, buffer.Length);
            return Encoding.ASCII
                .GetString(buffer, 0, read)
                .Contains("%PDF-", StringComparison.Ordinal);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string DescribeOpenFailure(Exception exception) =>
        exception.GetType().Name.Contains("Encrypted", StringComparison.Ordinal)
            ? "PDF 已加密或需要密码，轻译无法读取。"
            : $"PDF 无法打开，文件可能已损坏（{Describe(exception)}）。";

    private static string ReadTitle(PdfDocument document, string path)
    {
        var title = string.Empty;
        try
        {
            title = (document.Information.Title ?? string.Empty).Trim();
        }
        catch (Exception)
        {
            title = string.Empty;
        }

        return title.Length > 0
            ? title
            : Path.GetFileNameWithoutExtension(path);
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

    /// <summary>词字号的 0.5 分桶直方图，用来求全文档众数字号。</summary>
    private sealed class FontSizeHistogram
    {
        private readonly Dictionary<double, int> _buckets = new();

        public void Add(double fontSize)
        {
            if (!double.IsFinite(fontSize) || fontSize <= 0)
            {
                return;
            }

            var bucket = Math.Round(fontSize * 2, MidpointRounding.AwayFromZero) / 2;
            _buckets[bucket] = _buckets.TryGetValue(bucket, out var count)
                ? count + 1
                : 1;
        }

        /// <summary>众数；并列时取更小的字号（正文通常比标题小）。</summary>
        public double Mode() =>
            _buckets.Count == 0
                ? 0
                : _buckets
                    .OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key)
                    .First()
                    .Key;
    }
}

/// <summary>抽取出的段落（尚未分类）。文本与定位片段都由抽取层给出。</summary>
internal sealed record ExtractedParagraph(
    string Text,
    string PlainText,
    ScreenRect Rect,
    DocumentBlockStyle Style,
    IReadOnlyList<DocumentTextSpan> Spans,
    double MathWordRatio,
    int ReadingGroup,
    IReadOnlyList<DocumentTextLine>? TextLines = null)
{
    /// <summary>段落包含的原始文本行；拆分表格区域时按行取舍。</summary>
    public IReadOnlyList<DocumentTextLine> Lines => TextLines ?? [];
}

/// <summary>一页的抽取结果。</summary>
internal sealed record PageExtraction(
    DocumentPageInfo Page,
    IReadOnlyList<ExtractedParagraph> Paragraphs,
    IReadOnlyList<ScreenRect> Figures,
    IReadOnlyList<DocumentTableRegion> Tables,
    DocumentColumnLayout Columns,
    int UnresolvedWords,
    IReadOnlyList<string> Warnings)
{
    /// <summary>该页整体不可用时的空结果。</summary>
    public static PageExtraction Blank(DocumentPageInfo page) =>
        new(page, [], [], [], DocumentColumnLayout.Single, 0, []);
}

/// <summary>阅读顺序排序用的中间项。<see cref="Order"/> 是"段落的阅读序号"，
/// 占位块用 x.5 插在相邻段落之间。</summary>
internal sealed record PageItem(
    ScreenRect Rect,
    double Order,
    ExtractedParagraph? Paragraph,
    DocumentBlockKind Kind);
