using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 页眉 / 页脚 / 页码判定：页码样式正则、跨页重复（含数字归一）、首页大标题
/// 保护、单页/两页不触发、已跳过类型与图注不动。
/// </summary>
public sealed class DocumentDecorationPolicyTests
{
    private const double PageWidth = 612;
    private const double PageHeight = 792;
    private const double BodyFontSize = 10;

    private static ScreenRect PageBox =>
        ScreenRect.FromBounds(0, 0, PageWidth, PageHeight);

    private static DocumentBlock Block(
        string id,
        int pageNumber,
        string text,
        DocumentBlockKind kind = DocumentBlockKind.Body,
        double top = 300,
        double height = 12,
        double fontSize = BodyFontSize,
        DocumentBlockStatus status = DocumentBlockStatus.Pending,
        int readingOrder = 0) =>
        new()
        {
            Id = id,
            PageNumber = pageNumber,
            Rect = ScreenRect.FromBounds(72, top, 540, top + height),
            Kind = kind,
            Text = text,
            Style = new DocumentBlockStyle(fontSize),
            Status = status,
            ReadingOrder = readingOrder
        };

    private static DocumentBlock Header(
        string id,
        int pageNumber,
        string text,
        double fontSize = BodyFontSize) =>
        Block(id, pageNumber, text, top: 24, fontSize: fontSize);

    private static DocumentBlock Footer(
        string id,
        int pageNumber,
        string text,
        double fontSize = BodyFontSize,
        DocumentBlockKind kind = DocumentBlockKind.Body) =>
        Block(id, pageNumber, text, kind: kind, top: 756, fontSize: fontSize);

    private static DocumentLayout Layout(
        IReadOnlyList<DocumentBlock> blocks,
        int pageCount = 3,
        DocumentKind kind = DocumentKind.Pdf,
        string title = "",
        double bodyFontSize = BodyFontSize) =>
        new()
        {
            Kind = kind,
            Title = title,
            Pages = Enumerable.Range(1, pageCount)
                .Select(number => new DocumentPageInfo(number, PageBox))
                .ToArray(),
            Blocks = blocks,
            BodyFontSize = bodyFontSize
        };

    private static DocumentBlock Find(DocumentLayout layout, string id) =>
        layout.FindBlock(id) ??
        throw new InvalidOperationException($"布局里没有块 {id}");

    // ── 页码样式 ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData("3")]
    [InlineData("- 3 -")]
    [InlineData("— 12 —")]
    [InlineData("(3)")]
    [InlineData("第 3 页")]
    [InlineData("第3页，共10页")]
    [InlineData("第3页 共10页")]
    [InlineData("第3页/共10页")]
    [InlineData("第三页")]
    [InlineData("Page 3 of 10")]
    [InlineData("p. 3")]
    [InlineData("3 / 10")]
    [InlineData("iv")]
    public void LooksLikePageNumber_PageNumberStyles_ReturnsTrue(string text)
    {
        Assert.True(DocumentDecorationPolicy.LooksLikePageNumber(text));
    }

    [Theory]
    [InlineData("图 3")]
    [InlineData("Table 2")]
    [InlineData("Figure 3 shows the measured fidelity.")]
    [InlineData("3.1 方法")]
    [InlineData("第 3 节")]
    [InlineData("Volume 3")]
    [InlineData("共 3 项")]
    [InlineData("civil")]
    [InlineData("mild")]
    [InlineData("3 个样本")]
    [InlineData("")]
    public void LooksLikePageNumber_RegularText_ReturnsFalse(string text)
    {
        Assert.False(DocumentDecorationPolicy.LooksLikePageNumber(text));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("- 3 -")]
    [InlineData("第 3 页")]
    [InlineData("Page 3 of 10")]
    [InlineData("iv")]
    public void Apply_PageNumberBlockAtFooter_IsSkipped(string text)
    {
        var layout = Layout([Footer("p1-b9", 1, text)], pageCount: 1);

        var result = DocumentDecorationPolicy.Apply(layout);

        var skipped = Find(result, "p1-b9");
        Assert.Equal(DocumentBlockStatus.Skipped, skipped.Status);
        Assert.Equal(DocumentDecorationPolicy.SkipReason, skipped.SkipReason);
        Assert.Null(skipped.Translation);
    }

    // ── 跨页重复 ──────────────────────────────────────────────────────────

    [Fact]
    public void Apply_HeaderRepeatedOnThreePages_IsSkipped()
    {
        var layout = Layout(
        [
            Header("p1-h", 1, "Journal of Quantum Computing"),
            Header("p2-h", 2, "Journal of Quantum Computing"),
            Header("p3-h", 3, "Journal of Quantum Computing"),
            Block("p1-b", 1, "第一页正文段落。", readingOrder: 1),
            Block("p2-b", 2, "第二页正文段落。", readingOrder: 2)
        ]);

        var result = DocumentDecorationPolicy.Apply(layout);

        foreach (var id in new[] { "p1-h", "p2-h", "p3-h" })
        {
            var block = Find(result, id);
            Assert.Equal(DocumentBlockStatus.Skipped, block.Status);
            Assert.Equal(DocumentDecorationPolicy.SkipReason, block.SkipReason);
        }

        Assert.Equal(DocumentBlockStatus.Pending, Find(result, "p1-b").Status);
        Assert.Equal(DocumentBlockStatus.Pending, Find(result, "p2-b").Status);
    }

    [Fact]
    public void Apply_FooterRepeatedOnThreePages_IsSkipped()
    {
        var layout = Layout(
        [
            Footer("p1-f", 1, "arXiv:2401.12345 [quant-ph]"),
            Footer("p2-f", 2, "arXiv:2401.12345 [quant-ph]"),
            Footer("p3-f", 3, "arXiv:2401.12345 [quant-ph]")
        ]);

        var result = DocumentDecorationPolicy.Apply(layout);

        foreach (var id in new[] { "p1-f", "p2-f", "p3-f" })
        {
            Assert.Equal(DocumentBlockStatus.Skipped, Find(result, id).Status);
        }
    }

    [Fact]
    public void Apply_HeaderWithDifferentDigits_IsStillRepeated()
    {
        // 数字归一：页眉里的章节号/年份不同，但主体相同，仍算跨页重复。
        var layout = Layout(
        [
            Header("p2-h", 2, "第 1 章 引言"),
            Header("p3-h", 3, "第 2 章 引言"),
            Header("p4-h", 4, "第 3 章 引言")
        ],
            pageCount: 4);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p2-h").Status);
        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p3-h").Status);
        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p4-h").Status);
    }

    [Fact]
    public void Apply_HeaderOnTwoPagesOnly_IsNotSkipped()
    {
        var layout = Layout(
        [
            Header("p1-h", 1, "Proceedings of the Conference"),
            Header("p2-h", 2, "Proceedings of the Conference")
        ],
            pageCount: 2);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Fact]
    public void Apply_TopTextOnSinglePage_IsNotSkipped()
    {
        // 单页文档没有"跨页重复"证据，不能仅凭位置就跳过。
        var layout = Layout(
            [Header("p1-h", 1, "一段普通的短文字")],
            pageCount: 1);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
        Assert.Equal(DocumentBlockStatus.Pending, Find(result, "p1-h").Status);
    }

    [Fact]
    public void Apply_TextInBodyBandRepeatedAcrossPages_IsNotSkipped()
    {
        var layout = Layout(
        [
            Block("p1-b", 1, "Results"),
            Block("p2-b", 2, "Results"),
            Block("p3-b", 3, "Results")
        ],
            pageCount: 3);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Fact]
    public void Apply_TextLongerThanLimit_IsNotSkipped()
    {
        var text = new string('x', DocumentDecorationPolicy.MaxDecorationLength + 1);
        var layout = Layout(
        [
            Footer("p1-f", 1, text),
            Footer("p2-f", 2, text),
            Footer("p3-f", 3, text)
        ]);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    // ── 保护规则 ──────────────────────────────────────────────────────────

    [Fact]
    public void Apply_FirstPageLargeFontTitle_IsNotSkipped()
    {
        // 真实论文的标题常与后续页眉同文；首页顶部字号明显大于正文时必须保护。
        const string titleText = "轻译：划词与文档翻译";
        var layout = Layout(
        [
            Block(
                "p1-title",
                1,
                titleText,
                top: 40,
                height: 24,
                fontSize: BodyFontSize * 2),
            Header("p2-h", 2, titleText),
            Header("p3-h", 3, titleText),
            Header("p4-h", 4, titleText)
        ],
            pageCount: 4);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Equal(DocumentBlockStatus.Pending, Find(result, "p1-title").Status);
        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p2-h").Status);
        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p3-h").Status);
        Assert.Equal(DocumentBlockStatus.Skipped, Find(result, "p4-h").Status);
    }

    [Theory]
    [InlineData(DocumentBlockKind.Title)]
    [InlineData(DocumentBlockKind.Heading)]
    public void Apply_TitleAndHeadingKinds_AreNeverSkipped(DocumentBlockKind kind)
    {
        var layout = Layout(
        [
            Header("p1-h", 1, "Chapter 3: Methods", fontSize: BodyFontSize),
            Block("p2-h", 2, "Chapter 3: Methods", kind: kind, top: 24, readingOrder: 1),
            Block("p3-h", 3, "Chapter 3: Methods", kind: kind, top: 24, readingOrder: 2)
        ],
            pageCount: 3);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Theory]
    [InlineData(DocumentBlockKind.Table)]
    [InlineData(DocumentBlockKind.Figure)]
    [InlineData(DocumentBlockKind.Formula)]
    [InlineData(DocumentBlockKind.Reference)]
    [InlineData(DocumentBlockKind.Code)]
    public void Apply_AlreadySkippedKinds_AreNotMarked(DocumentBlockKind kind)
    {
        // 文本是纯页码样式、位置也在页脚，但这些类型本来就不翻译，不能改状态。
        var layout = Layout(
            [Block("p1-b", 1, "3", kind: kind, top: 756)],
            pageCount: 3);

        var result = DocumentDecorationPolicy.Apply(layout);

        var block = Find(result, "p1-b");
        Assert.Equal(DocumentBlockStatus.Pending, block.Status);
        Assert.Equal(string.Empty, block.SkipReason);
    }

    [Fact]
    public void Apply_FigureCaptionBlocks_AreNotTreatedAsDecoration()
    {
        // "Figure 1." / "Figure 2." 归一后都是 "figure#"，不能因此把图注当页眉。
        var layout = Layout(
        [
            Footer("p1-c", 1, "Figure 1.", kind: DocumentBlockKind.FigureCaption),
            Footer("p2-c", 2, "Figure 2.", kind: DocumentBlockKind.FigureCaption),
            Footer("p3-c", 3, "Figure 3.", kind: DocumentBlockKind.FigureCaption)
        ]);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Fact]
    public void Apply_MarkdownLayout_IsUnchanged()
    {
        var layout = Layout(
        [
            Header("p1-h", 1, "Journal of Quantum Computing"),
            Header("p2-h", 2, "Journal of Quantum Computing"),
            Header("p3-h", 3, "Journal of Quantum Computing")
        ],
            kind: DocumentKind.Markdown);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Fact]
    public void Apply_BlockOnUnknownPage_IsNotSkipped()
    {
        var layout = Layout(
            [Footer("p9-f", 9, "3")],
            pageCount: 2);

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }

    [Fact]
    public void Apply_EmptyLayout_IsUnchanged()
    {
        var layout = new DocumentLayout();

        var result = DocumentDecorationPolicy.Apply(layout);

        Assert.Same(layout, result);
    }
}
