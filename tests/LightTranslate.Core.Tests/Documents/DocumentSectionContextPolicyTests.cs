using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 文档上下文（最近标题）计算：标题继承、跨页延续、文档标题回退、空布局安全、
/// 空白折叠与超长截断。
/// </summary>
public sealed class DocumentSectionContextPolicyTests
{
    private static DocumentBlock Block(
        string id,
        string text,
        DocumentBlockKind kind = DocumentBlockKind.Body,
        int readingOrder = 0,
        int pageNumber = 1) =>
        new()
        {
            Id = id,
            PageNumber = pageNumber,
            Rect = ScreenRect.FromBounds(72, 100, 540, 112),
            Kind = kind,
            Text = text,
            ReadingOrder = readingOrder
        };

    private static DocumentLayout Layout(
        IReadOnlyList<DocumentBlock> blocks,
        string title = "") =>
        new()
        {
            Title = title,
            Pages =
            [
                new DocumentPageInfo(1, ScreenRect.FromBounds(0, 0, 612, 792))
            ],
            Blocks = blocks,
            BodyFontSize = 10
        };

    [Fact]
    public void Build_EmptyLayout_ReturnsEmptyDictionary()
    {
        var contexts = DocumentSectionContextPolicy.Build(new DocumentLayout());

        Assert.Empty(contexts);
    }

    [Fact]
    public void Build_NoTitleAndNoHeading_ReturnsEmptyDictionary()
    {
        var layout = Layout(
        [
            Block("p1-b0", "第一段。", readingOrder: 0),
            Block("p1-b1", "第二段。", readingOrder: 1)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Empty(contexts);
    }

    [Fact]
    public void Build_BlocksBeforeFirstHeading_FallBackToDocumentTitle()
    {
        var layout = Layout(
        [
            Block("p1-b0", "摘要。", readingOrder: 0),
            Block("p1-h1", "1 引言", DocumentBlockKind.Heading, readingOrder: 1),
            Block("p1-b2", "正文。", readingOrder: 2)
        ],
            title: "轻译论文");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("轻译论文", contexts["p1-b0"]);
        Assert.Equal("轻译论文", contexts["p1-h1"]);
        Assert.Equal("1 引言", contexts["p1-b2"]);
    }

    [Fact]
    public void Build_NearestHeadingWins_AndTitleIsOnlyFallback()
    {
        var layout = Layout(
        [
            Block("p1-b0", "第一段。", readingOrder: 0),
            Block("p1-h1", "1 引言", DocumentBlockKind.Heading, readingOrder: 1),
            Block("p1-b2", "第二段。", readingOrder: 2),
            Block("p1-h3", "2 方法", DocumentBlockKind.Heading, readingOrder: 3),
            Block("p1-b4", "第三段。", readingOrder: 4)
        ],
            title: "轻译论文");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("轻译论文", contexts["p1-b0"]);
        Assert.Equal("轻译论文", contexts["p1-h1"]);
        Assert.Equal("1 引言", contexts["p1-b2"]);
        Assert.Equal("1 引言", contexts["p1-h3"]);
        Assert.Equal("2 方法", contexts["p1-b4"]);
    }

    [Fact]
    public void Build_CrossPage_HeadingCarriesToLaterPages()
    {
        var layout = Layout(
        [
            Block("p1-h", "3 结果", DocumentBlockKind.Heading, readingOrder: 0),
            Block("p2-b", "第二页的正文。", readingOrder: 1, pageNumber: 2),
            Block("p3-b", "第三页的正文。", readingOrder: 2, pageNumber: 3)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("3 结果", contexts["p2-b"]);
        Assert.Equal("3 结果", contexts["p3-b"]);
    }

    [Fact]
    public void Build_NewHeadingReplacesPreviousContext()
    {
        var layout = Layout(
        [
            Block("p1-h0", "1 引言", DocumentBlockKind.Heading, readingOrder: 0),
            Block("p1-b1", "引言正文。", readingOrder: 1),
            Block("p1-h2", "2 方法", DocumentBlockKind.Heading, readingOrder: 2),
            Block("p1-b3", "方法正文。", readingOrder: 3)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("1 引言", contexts["p1-b1"]);
        Assert.Equal("2 方法", contexts["p1-b3"]);
    }

    [Fact]
    public void Build_TitleKindStartsNewSectionToo()
    {
        var layout = Layout(
        [
            Block("p1-h0", "第一部分", DocumentBlockKind.Title, readingOrder: 0),
            Block("p1-b1", "第一部分正文。", readingOrder: 1)
        ],
            title: "书名");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("书名", contexts["p1-h0"]);
        Assert.Equal("第一部分", contexts["p1-b1"]);
    }

    [Fact]
    public void Build_UsesReadingOrder_NotBlockListOrder()
    {
        var layout = Layout(
        [
            Block("p1-b2", "标题之后的正文。", readingOrder: 2),
            Block("p1-h1", "1 标题", DocumentBlockKind.Heading, readingOrder: 1),
            Block("p1-b0", "标题之前的正文。", readingOrder: 0)
        ],
            title: "书名");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("书名", contexts["p1-b0"]);
        Assert.Equal("书名", contexts["p1-h1"]);
        Assert.Equal("1 标题", contexts["p1-b2"]);
    }

    [Fact]
    public void Build_HeadingWithEmptyText_KeepsPreviousContext()
    {
        var layout = Layout(
        [
            Block("p1-h0", "1 引言", DocumentBlockKind.Heading, readingOrder: 0),
            Block("p1-b1", "正文。", readingOrder: 1),
            Block("p1-h2", "   ", DocumentBlockKind.Heading, readingOrder: 2),
            Block("p1-b3", "后续正文。", readingOrder: 3)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("1 引言", contexts["p1-b3"]);
    }

    [Fact]
    public void Build_CollapsesWhitespaceInHeadingAndTitle()
    {
        var layout = Layout(
        [
            Block(
                "p1-h0",
                "2.1   噪声\n  模型",
                DocumentBlockKind.Heading,
                readingOrder: 0),
            Block("p1-b1", "正文。", readingOrder: 1)
        ],
            title: "  轻译   文档 ");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal("轻译 文档", contexts["p1-h0"]);
        Assert.Equal("2.1 噪声 模型", contexts["p1-b1"]);
    }

    [Fact]
    public void Build_TruncatesOverlongHeading()
    {
        var heading = new string('长', 200);
        var layout = Layout(
        [
            Block("p1-h0", heading, DocumentBlockKind.Heading, readingOrder: 0),
            Block("p1-b1", "正文。", readingOrder: 1)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        var context = contexts["p1-b1"];
        Assert.Equal(DocumentSectionContextPolicy.MaxContextLength, context.Length);
        Assert.EndsWith("…", context);
    }

    [Fact]
    public void NormalizeContextText_StripsControlCharactersAndTrims()
    {
        Assert.Equal(string.Empty, DocumentSectionContextPolicy.NormalizeContextText(" \r\n\t "));
        Assert.Equal(
            "a b",
            DocumentSectionContextPolicy.NormalizeContextText(" a\u2028b "));
    }

    [Fact]
    public void Build_FirstHeadingWithoutTitle_OnlyFollowingBlocksGetContext()
    {
        var layout = Layout(
        [
            Block("p1-b0", "标题之前的正文。", readingOrder: 0),
            Block("p1-h1", "1 引言", DocumentBlockKind.Heading, readingOrder: 1),
            Block("p1-b2", "标题之后的正文。", readingOrder: 2)
        ]);

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.False(contexts.ContainsKey("p1-b0"));
        Assert.False(contexts.ContainsKey("p1-h1"));
        Assert.Equal("1 引言", contexts["p1-b2"]);
    }

    [Fact]
    public void Build_WithDocumentTitle_EveryBlockHasContext()
    {
        var layout = Layout(
        [
            Block("p1-b0", "第一段。", readingOrder: 0),
            Block("p1-b1", "第二段。", readingOrder: 1),
            Block("p1-b2", "第三段。", readingOrder: 2)
        ],
            title: "论文标题");

        var contexts = DocumentSectionContextPolicy.Build(layout);

        Assert.Equal(3, contexts.Count);
        Assert.All(
            contexts.Values,
            value => Assert.Equal("论文标题", value));
    }
}
