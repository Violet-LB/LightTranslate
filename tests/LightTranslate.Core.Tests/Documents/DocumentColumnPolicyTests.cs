using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 分栏判定：按"行内大间距"找栏缝，再逐个试算候选（栏宽、词数、两侧行宽比）。
/// 合成页 A4 竖版 595 × 842；双栏夹具左栏 40–265、右栏 300–525，栏缝 35 点。
/// </summary>
public sealed class DocumentColumnPolicyTests
{
    private static readonly ScreenRect Page = new(0, 0, 595, 842);

    private const double LeftColumnRight = 265;

    private const double RightColumnLeft = 300;

    private static DocumentWord Word(
        string text,
        double left,
        double top,
        double width = 35,
        double height = 10) =>
        new(
            text,
            new ScreenRect(left, top, width, height),
            new DocumentBlockStyle(10),
            IsMathFont: false,
            IsUnresolvedCid: false);

    /// <summary>一行 6 个词：词宽 35、词间距 3 点，整行占页宽约 38%。</summary>
    private static void AddLine(
        List<DocumentWord> words,
        double top,
        double columnLeft)
    {
        for (var i = 0; i < 6; i++)
        {
            words.Add(Word($"w{i}", columnLeft + (i * 38), top, 35));
        }
    }

    /// <summary>双栏正文：<paramref name="lines"/> 行，左右两栏共享基线。</summary>
    private static List<DocumentWord> TwoColumnWords(
        int lines = 30,
        double? gutterWordLeft = null,
        double? headerLineTop = null)
    {
        var words = new List<DocumentWord>();
        for (var i = 0; i < lines; i++)
        {
            var top = 100 + (i * 12);
            AddLine(words, top, 40);
            AddLine(words, top, RightColumnLeft);
        }

        if (gutterWordLeft is { } gutterLeft)
        {
            words.Add(Word("header", gutterLeft, 40, 30));
        }

        if (headerLineTop is { } top2)
        {
            for (var i = 0; i < 8; i++)
            {
                words.Add(Word("h", 72 + (i * 60), top2, 50));
            }
        }

        return words;
    }

    /// <summary>单栏正文：每行 4 个词铺满页宽、词间距 6 点。</summary>
    private static List<DocumentWord> SingleColumnWords(int lines = 45)
    {
        var words = new List<DocumentWord>();
        for (var i = 0; i < lines; i++)
        {
            var top = 100 + (i * 12);
            words.Add(Word("w0", 60, top, 120));
            words.Add(Word("w1", 186, top, 114));
            words.Add(Word("w2", 310, top, 110));
            words.Add(Word("w3", 426, top, 114));
        }

        return words;
    }

    // ── 双栏 ───────────────────────────────────────────────────────────

    [Fact]
    public void Detect_TwoColumnPage_FindsGutterAndReportsMultiColumn()
    {
        var layout = DocumentColumnPolicy.Detect(Page, TwoColumnWords());

        Assert.True(layout.IsMultiColumn);
        Assert.Equal(2, layout.Columns.Count);
        var gutter = Assert.Single(layout.Gutters);
        Assert.InRange(gutter.Left, LeftColumnRight - 2, LeftColumnRight + 2);
        Assert.InRange(gutter.Right, RightColumnLeft - 2, RightColumnLeft + 2);
        Assert.Contains("2 栏", layout.Reason);
    }

    [Fact]
    public void Detect_TwoColumnPage_ColumnsCoverBothHalves()
    {
        var layout = DocumentColumnPolicy.Detect(Page, TwoColumnWords());

        Assert.True(layout.Columns[0].Width > 240);
        Assert.True(layout.Columns[1].Width > 240);
    }

    [Fact]
    public void Detect_IsolatedHeaderWordInsideGutter_StillFindsTwoColumns()
    {
        // 页眉行里的孤立词落在栏缝上：它只是让这一行不贡献栏缝证据，
        // 不能否掉由 30 行正文支撑起来的栏缝。
        var layout = DocumentColumnPolicy.Detect(
            Page,
            TwoColumnWords(gutterWordLeft: 285));

        Assert.True(layout.IsMultiColumn);
        Assert.Equal(2, layout.Columns.Count);
    }

    [Fact]
    public void Detect_HeaderLineSpanningBothColumns_StillFindsTwoColumns()
    {
        // 页眉是通栏的一整行：同样不能否掉栏缝。
        var layout = DocumentColumnPolicy.Detect(
            Page,
            TwoColumnWords(headerLineTop: 60));

        Assert.True(layout.IsMultiColumn);
    }

    [Fact]
    public void Detect_MultiColumnPage_ReturnsFreshLayoutNotTheSharedSingle()
    {
        // 只有"未检出"才可能返回共享的 Single 实例，检出的版面必须是新对象。
        var layout = DocumentColumnPolicy.Detect(Page, TwoColumnWords());

        Assert.NotSame(DocumentColumnLayout.Single, layout);
    }

    // ── 单栏与各种不合法候选 ───────────────────────────────────────────

    [Fact]
    public void Detect_SingleColumnPage_IsNotMultiColumn()
    {
        var layout = DocumentColumnPolicy.Detect(Page, SingleColumnWords());

        Assert.False(layout.IsMultiColumn);
        Assert.Empty(layout.Columns);
        Assert.Empty(layout.Gutters);
    }

    [Fact]
    public void Detect_TooFewWords_ReturnsSharedSingle()
    {
        // 词数不足时统计没有意义：直接返回共享的 Single 实例。
        var layout = DocumentColumnPolicy.Detect(
            Page,
            TwoColumnWords(lines: 3));

        Assert.Same(DocumentColumnLayout.Single, layout);
    }

    [Fact]
    public void Detect_ZeroWidthPage_ReturnsSharedSingle()
    {
        var layout = DocumentColumnPolicy.Detect(
            new ScreenRect(0, 0, 0, 842),
            TwoColumnWords());

        Assert.Same(DocumentColumnLayout.Single, layout);
    }

    [Fact]
    public void Detect_GutterNarrowerThanMinimum_IsNotMultiColumn()
    {
        // 栏缝只有 8 点（< 595 × 2% = 11.9），是词间距不是栏缝。
        var words = new List<DocumentWord>();
        for (var i = 0; i < 30; i++)
        {
            var top = 100 + (i * 12);
            for (var w = 0; w < 6; w++)
            {
                words.Add(Word($"l{w}", 40 + (w * 38), top, 35));
                words.Add(Word($"r{w}", 273 + (w * 38), top, 35));
            }
        }

        var layout = DocumentColumnPolicy.Detect(Page, words);

        Assert.False(layout.IsMultiColumn);
    }

    [Fact]
    public void Detect_SideColumnNarrowerThanLineWidthFloor_IsNotMultiColumn()
    {
        // 右侧只有 20 点宽（行宽比 3% < 30%）：不是一根栏，多半是页边标记。
        var words = new List<DocumentWord>();
        for (var i = 0; i < 30; i++)
        {
            var top = 100 + (i * 12);
            for (var w = 0; w < 6; w++)
            {
                words.Add(Word($"l{w}", 40 + (w * 38), top, 35));
            }

            words.Add(Word("side", 570, top, 20));
        }

        var layout = DocumentColumnPolicy.Detect(Page, words);

        Assert.False(layout.IsMultiColumn);
    }

    [Fact]
    public void Detect_ColumnNarrowerThanWidthFloor_IsNotMultiColumn()
    {
        // 栏缝 60..80 会把左"栏"压到 60 点（< 595 × 12% = 71.4）。
        var words = new List<DocumentWord>();
        for (var i = 0; i < 30; i++)
        {
            var top = 100 + (i * 12);
            words.Add(Word("tiny", 20, top, 40));
            for (var w = 0; w < 6; w++)
            {
                words.Add(Word($"r{w}", 90 + (w * 38), top, 35));
            }
        }

        var layout = DocumentColumnPolicy.Detect(Page, words);

        Assert.False(layout.IsMultiColumn);
    }

    [Fact]
    public void Detect_SingleWordPerLineWithoutInnerGap_IsNotMultiColumn()
    {
        // 每行一个跨页宽的长词：行内没有任何间距，检不出栏缝。
        var words = new List<DocumentWord>();
        for (var i = 0; i < 60; i++)
        {
            words.Add(Word("body", 72, 100 + (i * 12), 448));
        }

        var layout = DocumentColumnPolicy.Detect(Page, words);

        Assert.False(layout.IsMultiColumn);
    }

    [Fact]
    public void Detect_ThreeColumnPage_UsesTheFirstLegalGutter()
    {
        // 保守近似：实现一次只接受一条栏缝（2 栏），三栏版面按最靠左的合法栏缝切分。
        // 不这样做就得处理 3 栏的阅读顺序，收益低、风险高。
        var words = new List<DocumentWord>();
        for (var i = 0; i < 30; i++)
        {
            var top = 100 + (i * 12);
            for (var w = 0; w < 5; w++)
            {
                words.Add(Word($"a{w}", 30 + (w * 38), top, 35));
                words.Add(Word($"b{w}", 265 + (w * 38), top, 35));
                words.Add(Word($"c{w}", 500 + (w * 18), top, 15));
            }
        }

        var layout = DocumentColumnPolicy.Detect(Page, words);

        Assert.True(layout.IsMultiColumn);
        Assert.Equal(2, layout.Columns.Count);
        Assert.Single(layout.Gutters);
    }

    [Fact]
    public void Single_HasNoColumnsAndIsNotMultiColumn()
    {
        Assert.Empty(DocumentColumnLayout.Single.Columns);
        Assert.Empty(DocumentColumnLayout.Single.Gutters);
        Assert.False(DocumentColumnLayout.Single.IsMultiColumn);
        Assert.Contains("单栏", DocumentColumnLayout.Single.Reason);
    }

    // ── DescribeGutters（诊断输出） ────────────────────────────────────

    [Fact]
    public void DescribeGutters_TwoColumnPage_ExplainsTheGutter()
    {
        var lines = DocumentColumnPolicy.DescribeGutters(Page, TwoColumnWords());

        Assert.NotEmpty(lines);
        // 只断言"说清了什么"，不写死坐标：诊断文案会随算法调整。
        Assert.Contains(lines, line => line.Contains('行', StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("栏缝", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains('栏', StringComparison.Ordinal));
    }

    [Fact]
    public void DescribeGutters_SingleColumnPage_ReportsNoGutterCoordinates()
    {
        var lines = DocumentColumnPolicy.DescribeGutters(
            Page,
            SingleColumnWords());

        Assert.NotEmpty(lines);
        Assert.DoesNotContain(lines, line => line.StartsWith("栏缝 ", StringComparison.Ordinal));
    }

    [Fact]
    public void DescribeGutters_NoWords_DoesNotThrow()
    {
        var lines = DocumentColumnPolicy.DescribeGutters(Page, []);

        Assert.NotEmpty(lines);
    }
}
