using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// "通栏标题 + 双栏正文"的纵向分段（<see cref="DocumentBandLayout"/>）与按栏聚类。
/// 合成页 612 × 792（美式 Letter）：左上角为原点，标题横跨整页，正文左栏 40–265、
/// 右栏 300–525，栏缝 35 点。
/// </summary>
public sealed class DocumentColumnBandTests
{
    private static readonly ScreenRect Page = new(0, 0, 612, 792);

    [Fact]
    public void NarrowAbstractDoesNotTurnWiderBodyLinesIntoPageSpanningText()
    {
        var words=TitleWords(50);
        for (var i=0;i<24;i++)
        {
            var y=115+14*i;
            // 旧版存档的栏缝由摘要行末和右栏行首确定。正文多出 19pt，右栏恰好错开 3pt。
            var end=i<14 ? 272 : 291;
            words.AddRange([Word("L1",80,y,80),Word("L2",165,y,end-165),
                Word("R1",306,y+3,80),Word("R2",390,y+3,100)]);
        }
        var layout=new DocumentColumnLayout([new(0,0,272,792),new(306,0,306,792)],[new(272,0,34,792)],"saved");
        var groups=DocumentTextBlockBuilder.BuildLines(new(1,Page,words,layout));
        Assert.Equal(49,groups.Count);
        Assert.Contains("ErrorCorrection",groups[0].Line.Text);
        Assert.All(groups.Skip(1).Take(24),g=>Assert.Equal("L1 L2",g.Line.Text));
        Assert.All(groups.Skip(25),g=>Assert.Equal("R1 R2",g.Line.Text));
    }

    [Fact]
    public void ShortContinuationUsesMatchingGutterAboveWideMaterial()
    {
        var prior = new ScreenRect(266, 0, 34, Page.Height);
        var words = CompactContinuation();
        var layout = DocumentColumnPolicy.ForPage(Page, words, [prior]);
        Assert.True(layout.IsMultiColumn);
        var lines = DocumentTextBlockBuilder.BuildLines(new(1, Page, words, layout));
        Assert.DoesNotContain(lines, l => l.Line.Text.StartsWith("left") && l.Line.Text.Contains("right"));
        Assert.Contains(lines, l => l.ColumnIndex == 1 && l.Line.Text.StartsWith("right"));
        Assert.Equal(13, lines.Count(l => l.Line.Text.Contains("ErrorCorrection")));
        Assert.All(lines.Where(l => l.Line.Text.Contains("ErrorCorrection")),
            l => Assert.Contains("Beginners", l.Line.Text));
    }

    [Fact]
    public void APreviousGutterAloneDoesNotSplitWideProseOrSparseLabels()
    {
        var prior = new ScreenRect(266, 0, 34, Page.Height);
        var wide = Enumerable.Range(0, 22).SelectMany(i => TitleWords(50 + i * 14)).ToList();
        Assert.False(DocumentColumnPolicy.ForPage(Page, wide, [prior]).IsMultiColumn);
        var words = CompactContinuation();
        Assert.False(DocumentColumnPolicy.ForPage(Page, words, [new(227, 0, 36, Page.Height)]).IsMultiColumn);
        words.RemoveAll(w => w.Rect.Top < 135 && w.Rect.Left >= 300 && w.Rect.Top > 85);
        Assert.False(DocumentColumnPolicy.ForPage(Page, words, [prior]).IsMultiColumn);
    }

    [Fact]
    public void AlignedFormulasProvideSupportOnlyAcrossAClearGutter()
    {
        var prior = new ScreenRect(266, 0, 34, Page.Height);
        var words = CompactContinuation();
        words.RemoveAll(w => w.Rect.Top is > 80 and < 270 && w.Rect.Left >= 300);
        for (var i = 0; i < 8; i++) words.Add(Word("eq", i == 0 ? 300 : 350 + i * 8, 80 + i * 14, 72));
        for (var i = 0; i < 20; i++) words.AddRange(TitleWords(492 + i * 14));
        foreach (var y in new[] { 234, 248 })
            words.AddRange([Word("right", 300, y, 44), Word("side", 348, y, 70), Word("text", 422, y, 90)]);
        Assert.False(DocumentColumnPolicy.Detect(Page, words).IsMultiColumn);
        Assert.True(DocumentColumnPolicy.ForPage(Page, words, [prior]).IsMultiColumn);
        words.AddRange(TitleWords(206));
        var withoutSupport = DocumentColumnPolicy.ForPage(Page, words, [prior]);
        Assert.False(withoutSupport.IsMultiColumn, withoutSupport.Reason);
    }

    private static List<DocumentWord> CompactContinuation()
    {
        var words = TitleWords(35);
        for (var i = 0; i < 13; i++)
        {
            var y = 80 + i * 14;
            words.AddRange([Word("left", 40, y, 56), Word("side", 100, y, 76), Word("text", 180, y, 85)]);
            if (i < 3) words.Add(Word("right", 300, y + 2, 44));
            if (i < 2) words.AddRange([Word("side", 348, y + 2, 70), Word("text", 422, y + 2, 90)]);
        }
        for (var i = 0; i < 12; i++) words.AddRange(TitleWords(320 + i * 14));
        return words;
    }

    private const double LeftColumnRight = 265;

    private const double RightColumnLeft = 300;

    private static DocumentWord Word(
        string text,
        double left,
        double top,
        double width,
        double height = 10) =>
        new(
            text,
            new ScreenRect(left, top, width, height),
            new DocumentBlockStyle(10),
            IsMathFont: false,
            IsUnresolvedCid: false);

    /// <summary>通栏标题：4 个词横跨页面中线（"ErrorCorrection" 压住中线）。</summary>
    private static List<DocumentWord> TitleWords(double top = 100) =>
    [
        Word("Quantum", 40, top, 90),
        Word("ErrorCorrection", 140, top, 200),
        Word("for", 350, top, 40),
        Word("Beginners", 400, top, 170)
    ];

    /// <summary>
    /// 双栏正文：左右两栏的每一行共享同一条基线（真实双栏排版就是这样），
    /// 每行 6 个词、词间距 3 点、栏缝 35 点，共 <paramref name="lines"/> 行。
    /// </summary>
    private static List<DocumentWord> TwoColumnBodyWords(
        double top = 200,
        int lines = 30,
        int breakAfterLine = -1,
        double extraGap = 0)
    {
        var words = new List<DocumentWord>();
        var lineTop = top;
        for (var i = 0; i < lines; i++)
        {
            if (i > 0)
            {
                lineTop += 12;
                if (i - 1 == breakAfterLine)
                {
                    lineTop += extraGap;
                }
            }

            for (var w = 0; w < 6; w++)
            {
                words.Add(Word("left", 40 + (w * 38), lineTop, 35));
                words.Add(Word("right", RightColumnLeft + (w * 38), lineTop, 35));
            }
        }

        return words;
    }

    /// <summary>单栏正文：每行 4 个词铺满页宽，词间距 6 点，没有任何栏缝。</summary>
    private static List<DocumentWord> SingleColumnBodyWords(
        double top = 100,
        int lines = 45)
    {
        var words = new List<DocumentWord>();
        for (var i = 0; i < lines; i++)
        {
            var lineTop = top + (i * 12);
            words.Add(Word("w0", 60, lineTop, 120));
            words.Add(Word("w1", 186, lineTop, 114));
            words.Add(Word("w2", 310, lineTop, 110));
            words.Add(Word("w3", 426, lineTop, 114));
        }

        return words;
    }

    private static DocumentLineRequest Request(IReadOnlyList<DocumentWord> words) =>
        new(1, Page, words, DocumentColumnLayout.Single);

    private static IReadOnlyList<DocumentWord> TitleAndTwoColumnBody(
        int breakAfterLine = -1,
        double extraGap = 0)
    {
        var words = TitleWords();
        words.AddRange(TwoColumnBodyWords(
            breakAfterLine: breakAfterLine,
            extraGap: extraGap));
        return words;
    }

    // ── DetectBands ────────────────────────────────────────────────────

    [Fact]
    public void DetectBands_FullWidthTitlePlusTwoColumnBody_FindsTwoColumns()
    {
        var words = TitleAndTwoColumnBody();

        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        Assert.All(bands, band => Assert.True(band.Columns.IsMultiColumn));
        Assert.Contains(bands, band => band.ColumnIndex == 0);
        Assert.Contains(bands, band => band.ColumnIndex == 1);
        Assert.Equal(2, bands.Count(band => band.ColumnIndex >= 0));
    }

    [Fact]
    public void DetectBands_FullWidthTitle_FormsItsOwnFullWidthBand()
    {
        var words = TitleAndTwoColumnBody();

        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        // 通栏段用 -1 标记：它既不属于左栏也不属于右栏。
        var fullWidth = Assert.Single(bands.Where(band => band.ColumnIndex < 0));
        Assert.InRange(fullWidth.Box.Top, 90, 110);
        Assert.InRange(fullWidth.Box.Bottom, 100, 120);
    }

    [Fact]
    public void DetectBands_ColumnsStaggeredByThreePoints_StillFindsTwoColumns()
    {
        // 左右栏基线差 3 点：基线聚类会把它们并进同一个基线组，
        // 必须靠"行内大间距"再把两栏拆开。
        var words = TitleAndTwoColumnBody();
        var staggered = words
            .Select(word => word.Rect.Left >= RightColumnLeft && word.Rect.Top >= 200
                ? word with
                {
                    Rect = new ScreenRect(
                        word.Rect.X,
                        word.Rect.Y + 3,
                        word.Rect.Width,
                        word.Rect.Height)
                }
                : word)
            .ToArray();

        var bands = DocumentColumnPolicy.DetectBands(Page, staggered);

        Assert.Contains(bands, band => band.ColumnIndex == 1);
    }

    [Fact]
    public void DetectBands_SingleColumnPage_ReturnsOneSingleColumnBand()
    {
        var bands = DocumentColumnPolicy.DetectBands(Page, SingleColumnBodyWords());

        var band = Assert.Single(bands);
        Assert.False(band.Columns.IsMultiColumn);
        Assert.Equal(-1, band.ColumnIndex);
    }

    [Fact]
    public void DetectBands_NoWords_ReturnsEmpty() =>
        Assert.Empty(DocumentColumnPolicy.DetectBands(Page, []));

    [Fact]
    public void DetectBands_EveryBandCoversItsWords()
    {
        var words = TitleAndTwoColumnBody();

        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        // 分段必须覆盖全部词，否则 BuildColumnAwareGroups 会静默丢掉标题。
        foreach (var word in words)
        {
            Assert.Contains(
                bands,
                band => word.Rect.CenterY >= band.Box.Top &&
                    word.Rect.CenterY <= band.Box.Bottom);
        }
    }

    // ── BuildColumnAwareGroups ─────────────────────────────────────────

    [Fact]
    public void BuildColumnAwareGroups_LeftColumnBandComesBeforeRightColumnBand()
    {
        var words = TitleAndTwoColumnBody();
        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        var groups = DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(words),
            bands);

        var left = groups.Where(group => group.ColumnIndex == 0).ToArray();
        var right = groups.Where(group => group.ColumnIndex == 1).ToArray();
        Assert.NotEmpty(left);
        Assert.NotEmpty(right);
        Assert.True(
            left.Max(group => group.ParagraphIndex) <
            right.Min(group => group.ParagraphIndex));
    }

    [Fact]
    public void BuildColumnAwareGroups_ColumnIndexMatchesEveryBodyLine()
    {
        var words = TitleAndTwoColumnBody();
        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        var groups = DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(words),
            bands);

        foreach (var group in groups.Where(group => group.Line.Rect.Top > 150))
        {
            if (group.ColumnIndex == 1)
            {
                Assert.True(group.Line.Rect.Left >= RightColumnLeft);
            }
            else
            {
                Assert.Equal(0, group.ColumnIndex);
                Assert.True(group.Line.Rect.Right <= LeftColumnRight + 1);
            }
        }
    }

    [Fact]
    public void BuildColumnAwareGroups_ParagraphIndexIsMonotonicWithinAColumn()
    {
        var words = TitleAndTwoColumnBody();
        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        var groups = DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(words),
            bands);

        foreach (var column in groups.GroupBy(group => group.ColumnIndex))
        {
            var ordered = column
                .OrderBy(group => group.Line.Rect.Top)
                .Select(group => group.ParagraphIndex)
                .ToArray();
            for (var i = 1; i < ordered.Length; i++)
            {
                Assert.True(ordered[i] >= ordered[i - 1]);
            }
        }
    }

    [Fact]
    public void BuildColumnAwareGroups_ParagraphGapInsideAColumn_StartsANewParagraph()
    {
        var words = TitleAndTwoColumnBody(breakAfterLine: 14, extraGap: 30);
        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        var groups = DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(words),
            bands);

        // 每栏内被大间距切成 2 段，加上通栏标题，全文共 5 个连续段落。
        var paragraphs = groups
            .Select(group => group.ParagraphIndex)
            .Distinct()
            .OrderBy(index => index)
            .ToArray();
        Assert.Equal(5, paragraphs.Length);
        Assert.Equal(paragraphs, Enumerable.Range(paragraphs[0], 5));
    }

    [Fact]
    public void BuildColumnAwareGroups_FirstParagraphIndexIsRespected()
    {
        var words = TitleAndTwoColumnBody();
        var bands = DocumentColumnPolicy.DetectBands(Page, words);

        var groups = DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(words),
            bands,
            firstParagraphIndex: 7);

        Assert.Equal(7, groups.Min(group => group.ParagraphIndex));
    }

    [Fact]
    public void BuildColumnAwareGroups_EmptyBands_ReturnsEmpty() =>
        Assert.Empty(DocumentColumnPolicy.BuildColumnAwareGroups(
            Request(TitleWords()),
            []));

    // ── 与 BuildLines 的集成：标题不丢、左右栏不再逐行交错 ───────────

    [Fact]
    public void BuildLines_FullWidthTitlePlusTwoColumnBody_KeepsTheTitle()
    {
        var words = TitleAndTwoColumnBody();

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Contains(
            groups,
            group => group.Line.Text.Contains("Beginners", StringComparison.Ordinal));
    }

    [Fact]
    public void BuildLines_TwoColumnBody_DoesNotInterleaveLeftAndRightColumns()
    {
        var words = TitleAndTwoColumnBody();

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        // 阅读顺序必须是"左栏读完后才进右栏"：第一条右栏正文行之后不能再出现左栏行。
        var body = groups
            .Where(group => group.Line.Rect.Top > 150)
            .ToArray();
        var firstRight = Array.FindIndex(body, group => group.ColumnIndex == 1);
        Assert.True(firstRight > 0);
        Assert.DoesNotContain(body.Skip(firstRight), group => group.ColumnIndex == 0);
    }

    [Fact]
    public void BuildLines_TwoColumnBody_KeepsEveryLineInItsOwnColumn()
    {
        var words = TitleAndTwoColumnBody();

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        var body = groups
            .Where(group => group.Line.Rect.Top > 150)
            .ToArray();
        Assert.Equal(60, body.Length);
        Assert.Equal(2, body.Select(group => group.ColumnIndex).Distinct().Count());
    }

    [Fact]
    public void BuildLines_SingleColumnPage_ReturnsEveryLine()
    {
        var words = SingleColumnBodyWords();

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal(45, groups.Count);
        Assert.All(groups, group => Assert.Equal(0, group.ColumnIndex));
    }
}
