using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 表格区域判定：① 框线规则（booktabs 三线表 / 全网格表）；② 列对齐规则（无框线表）。
/// </summary>
public sealed class DocumentTablePolicyTests
{
    /// <summary>A4 竖版：595 × 842 点。</summary>
    private static readonly ScreenRect Page = new(0, 0, 595, 842);

    private static DocumentSegment Horizontal(double left, double right, double y) =>
        new(left, y, right, y);

    /// <summary>一条居中的标题行：整行只有一段连续文字，切不出多个"表格单元"。</summary>
    private static DocumentTextLine CenteredTitleLine(string text, double top) =>
        Line(text, [(105, 490)], top, height: 36);

    private static DocumentSegment Vertical(double x, double top, double bottom) =>
        new(x, top, x, bottom);

    private static DocumentTextLine Line(
        string text,
        IEnumerable<(double Left, double Right)> words,
        double top,
        double height = 10) =>
        new(
            1,
            text,
            ScreenRect.FromBounds(
                words.Min(word => word.Left),
                top,
                words.Max(word => word.Right),
                top + height),
            new DocumentBlockStyle(9),
            words
                .Select(word => ScreenRect.FromBounds(
                    word.Left,
                    top,
                    word.Right,
                    top + height))
                .ToArray())
        {
            // 抽取层会把页宽交给判定：单元宽度按"页宽的 30%"衡量。
            PageWidth = Page.Width
        };

    // ── 规则 ①：框线 ────────────────────────────────────────────────────

    [Fact]
    public void DetectFromSegments_BooktabsThreeLineTable_IsDetected()
    {
        // 上下两条长横线（595 × 0.14 = 83.3 点以上算长横线）。
        DocumentSegment[] segments =
        [
            Horizontal(72, 523, 300),
            Horizontal(72, 523, 420)
        ];

        var regions = DocumentTablePolicy.DetectFromSegments(1, Page, segments);

        var region = Assert.Single(regions);
        Assert.True(region.Rect.Width >= Page.Width * 0.4);
        Assert.Contains("横线", region.Reason);
        Assert.Equal(1, region.PageNumber);
    }

    [Fact]
    public void DetectFromSegments_FullGridTable_IsDetected()
    {
        // 两条横线隔着 200 点（整块表体），但两根竖框线把它们连成一张网格表。
        DocumentSegment[] segments =
        [
            Horizontal(100, 500, 200),
            Horizontal(100, 500, 400),
            Vertical(100, 200, 400),
            Vertical(500, 200, 400)
        ];

        var regions = DocumentTablePolicy.DetectFromSegments(1, Page, segments);

        var region = Assert.Single(regions);
        Assert.Contains("横线", region.Reason);
        Assert.Contains("竖线", region.Reason);
        Assert.True(region.Rect.Height > 190);
    }

    [Fact]
    public void DetectFromSegments_GridTableWithRowRules_IsDetected()
    {
        // 常见网格表：每个表行都有自己的横线。
        DocumentSegment[] segments =
        [
            Horizontal(72, 523, 300),
            Horizontal(72, 523, 320),
            Horizontal(72, 523, 340),
            Horizontal(72, 523, 360),
            Vertical(72, 300, 360),
            Vertical(523, 300, 360)
        ];

        var regions = DocumentTablePolicy.DetectFromSegments(1, Page, segments);

        var region = Assert.Single(regions);
        Assert.True(region.Rect.Height >= 59);
    }

    [Fact]
    public void DetectFromSegments_SingleRuleBridgingTwoVerticals_IsNotDetected()
    {
        // 一条横线 + 两条竖线：可能是页面分隔线与分栏线，不是表格。
        DocumentSegment[] segments =
        [
            Horizontal(100, 500, 300),
            Vertical(100, 100, 500),
            Vertical(500, 100, 500)
        ];

        Assert.Empty(DocumentTablePolicy.DetectFromSegments(1, Page, segments));
    }

    [Fact]
    public void DetectFromSegments_ShortUnderlineInBodyText_IsNotDetected()
    {
        // 正文里的短下划线（60 点 < 83.3 点门槛）。
        DocumentSegment[] segments =
        [
            Horizontal(72, 132, 300),
            Horizontal(72, 132, 420)
        ];

        Assert.Empty(DocumentTablePolicy.DetectFromSegments(1, Page, segments));
    }

    [Fact]
    public void DetectFromSegments_SingleHorizontalRule_IsNotDetected()
    {
        Assert.Empty(DocumentTablePolicy.DetectFromSegments(
            1,
            Page,
            [Horizontal(72, 523, 300)]));
    }

    [Fact]
    public void DetectFromSegments_TwoRulesOnUnrelatedPagesApart_AreNotOneTable()
    {
        // 两栏页面里两条孤立的分隔线（间距 400 点）不能被合并成一个贯穿全页的"表格"。
        DocumentSegment[] segments =
        [
            Horizontal(72, 523, 120),
            Horizontal(72, 523, 700)
        ];

        Assert.Empty(DocumentTablePolicy.DetectFromSegments(1, Page, segments));
    }

    [Fact]
    public void DetectFromSegments_TallMultiRowTable_IsStillDetected()
    {
        // 真正的多行表格：横线间距与行高同数量级，必须仍然命中。
        var segments = new List<DocumentSegment>();
        for (var row = 0; row < 12; row++)
        {
            segments.Add(Horizontal(72, 523, 100 + (row * 22)));
        }

        var regions = DocumentTablePolicy.DetectFromSegments(1, Page, segments);

        var region = Assert.Single(regions);
        Assert.True(region.Rect.Height >= 200);
    }

    [Fact]
    public void DetectFromSegments_EmptySegmentsOrZeroWidthPage_IsEmpty()
    {
        Assert.Empty(DocumentTablePolicy.DetectFromSegments(1, Page, []));
        Assert.Empty(DocumentTablePolicy.DetectFromSegments(
            1,
            new ScreenRect(0, 0, 0, 842),
            [Horizontal(72, 523, 300), Horizontal(72, 523, 420)]));
    }

    // ── 规则 ②：列对齐 ─────────────────────────────────────────────────

    /// <summary>恰好 <see cref="DocumentTablePolicy.MinColumnarRows"/> 行 × 2 列的对齐表格。</summary>
    private static IReadOnlyList<DocumentTextLine> TwoColumnTableRows() =>
    [
        .. Enumerable
            .Range(0, DocumentTablePolicy.MinColumnarRows)
            .Select(index => Line(
                index == 0 ? "Qubit T1(us)" : $"Q{index} 25.1",
                [(72, 120), (300, 360)],
                200 + (index * 20)))
    ];

    [Fact]
    public void DetectColumnar_MinimumAlignedRowsWithTwoCells_AreDetected()
    {
        var regions = DocumentTablePolicy.DetectColumnar(1, TwoColumnTableRows());

        var region = Assert.Single(regions);
        Assert.Contains("列对齐", region.Reason);
        Assert.True(region.Rect.Width > 200);
    }

    [Fact]
    public void DetectColumnar_FewerThanMinimumRows_IsNotDetected()
    {
        // 行数下限由 MinColumnarRows 决定（当前为 4：3 行太容易被"对齐的正文"凑出来）。
        var rows = TwoColumnTableRows()
            .Take(DocumentTablePolicy.MinColumnarRows - 1)
            .ToArray();
        var extra = Line("Q9 1.0", [(72, 120), (300, 360)], 400);

        Assert.Empty(DocumentTablePolicy.DetectColumnar(1, rows));
        Assert.Empty(DocumentTablePolicy.DetectColumnar(1, [.. rows, extra]));
    }

    [Fact]
    public void DetectColumnar_ProseWithNormalWordSpacing_IsNotDetected()
    {
        // 普通段落：行内只有正常词距（6 点），没有任何"单元"。
        var lines = new List<DocumentTextLine>();
        for (var i = 0; i < 10; i++)
        {
            lines.Add(Line(
                "The measured fidelity stays above the threshold.",
                [(72, 140), (146, 214), (220, 288), (294, 360)],
                100 + (i * 12)));
        }

        Assert.Empty(DocumentTablePolicy.DetectColumnar(1, lines));
    }

    [Fact]
    public void DetectColumnar_SingleWordPerLine_IsNotDetected()
    {
        var lines = new List<DocumentTextLine>();
        for (var i = 0; i < 6; i++)
        {
            lines.Add(Line("word", [(72, 110)], 100 + (i * 12)));
        }

        Assert.Empty(DocumentTablePolicy.DetectColumnar(1, lines));
    }

    [Fact]
    public void DetectColumnar_AlignedRowsSeparatedByALargeGap_AreTwoTablesNotOne()
    {
        // 两段之间隔着 340 点：必须切成两个区域，不能跨过空白连成一张表。
        var rows = new List<DocumentTextLine>();
        for (var i = 0; i < DocumentTablePolicy.MinColumnarRows; i++)
        {
            rows.Add(Line($"Q{i} 25.1", [(72, 120), (300, 360)], 200 + (i * 20)));
            rows.Add(Line($"R{i} 12.0", [(72, 120), (300, 360)], 600 + (i * 20)));
        }

        var regions = DocumentTablePolicy.DetectColumnar(1, rows);

        Assert.Equal(2, regions.Count);
        Assert.All(regions, region => Assert.True(region.Rect.Height < 100));
    }

    [Fact]
    public void DetectColumnar_AbstractParagraphWithWideCells_IsNotDetected()
    {
        // 两端对齐的摘要：词间距被拉开后也能切出"单元"，但每个单元又长又宽。
        // 若这里误判成表格，落在区域里的正文块会被判成 Table 整段不翻译。
        var lines = new List<DocumentTextLine>();
        for (var i = 0; i < 5; i++)
        {
            lines.Add(Line(
                "abstract text with a long left cell and a short right cell",
                [
                    (72, 130), (136, 194), (200, 258), (264, 322),
                    (460, 500)
                ],
                100 + (i * 14)));
        }

        Assert.Empty(DocumentTablePolicy.DetectColumnar(1, lines));
    }

    [Fact]
    public void DetectColumnar_SingleHeadingLineBeforeTheTable_IsNotAbsorbed()
    {
        // 表格上方的章节标题只有 1 个单元：不能把它吸进列对齐区域，
        // 否则标题所在的那片区域都会被判成"表格数据不翻译"。
        var rows = new List<DocumentTextLine>
        {
            Line("Introduction", [(72, 160)], 180)
        };
        for (var i = 0; i < DocumentTablePolicy.MinColumnarRows; i++)
        {
            rows.Add(Line($"Q{i} 25.1", [(72, 120), (300, 360)], 200 + (i * 20)));
        }

        var regions = DocumentTablePolicy.DetectColumnar(1, rows);

        var region = Assert.Single(regions);
        Assert.True(region.Rect.Top >= 199);
    }

    [Fact]
    public void DetectColumnar_TableCaptionLineAboveTheTable_IsNotAbsorbed()
    {
        // 表注行（1 个单元）同理不能进区域：它是要翻译的，不是表格数据。
        var rows = new List<DocumentTextLine>
        {
            Line("Table 1. Device parameters.", [(72, 220)], 180)
        };
        for (var i = 0; i < DocumentTablePolicy.MinColumnarRows; i++)
        {
            rows.Add(Line($"Q{i} 25.1", [(72, 120), (300, 360)], 200 + (i * 20)));
        }

        var regions = DocumentTablePolicy.DetectColumnar(1, rows);

        var region = Assert.Single(regions);
        Assert.True(region.Rect.Top >= 199);
    }

    [Fact]
    public void Detect_MergesBothRules_WithoutDuplicating()
    {
        DocumentSegment[] segments =
        [
            Horizontal(72, 523, 300),
            Horizontal(72, 523, 330)
        ];
        var lines = TwoColumnTableRows();

        // 两条横线 + 真正的两列表格行：框线规则与列对齐规则都会命中同一块区域，
        // 合并后只能留下一个区域。
        var regions = DocumentTablePolicy.Detect(1, Page, segments, lines);

        Assert.Single(regions);
    }

    [Fact]
    public void Detect_TwoDecorativeRulesAroundCenteredText_IsNotATable()
    {
        // 回归：论文标题上下各有一条装饰性长横线，它们之间的距离落进"三线表"的
        // 间距阈值里，旧实现会由此造出一个覆盖标题的表格区域，把标题判成
        // "表格数据不翻译"整块丢掉（实测在自有夹具上丢掉了论文标题）。
        // 收紧后的判据要求区域里能切出"多行 × 多列"的文本，居中标题切不出多列。
        DocumentSegment[] segments =
        [
            Horizontal(72, 523, 300),
            Horizontal(72, 523, 330)
        ];
        var lines = new List<DocumentTextLine>
        {
            CenteredTitleLine("MMSPEC: Benchmarking Speculative Decoding", 310),
            CenteredTitleLine("for Vision-Language Models", 330)
        };

        var regions = DocumentTablePolicy.Detect(1, Page, segments, lines);

        Assert.Empty(regions);
    }
}
