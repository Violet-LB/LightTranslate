using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 词 → 行 → 段落聚类，以及段落文本的拼接规则（连字符、CJK 空格）。
/// </summary>
public sealed class DocumentTextBlockBuilderTests
{
    private const double FontSize = 10;

    private static DocumentWord Word(
        string text,
        double left,
        double top,
        double width = 30,
        double height = 10) =>
        new(
            text,
            new ScreenRect(left, top, width, height),
            new DocumentBlockStyle(FontSize),
            IsMathFont: false,
            IsUnresolvedCid: false);

    private static DocumentLineRequest Request(
        IReadOnlyList<DocumentWord> words,
        DocumentColumnLayout? columns = null) =>
        new(
            1,
            new ScreenRect(0, 0, 595, 842),
            words,
            columns ?? DocumentColumnLayout.Single);

    // ── 词 → 行 ─────────────────────────────────────────────────────────

    [Fact]
    public void BuildLines_WordsOnSameBaseline_FormOneLine()
    {
        DocumentWord[] words =
        [
            Word("Hello", 72, 100),
            Word("world", 110, 100)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        var group = Assert.Single(groups);
        Assert.Equal("Hello world", group.Line.Text);
        Assert.Equal(2, group.Line.WordRects.Count);
    }

    [Fact]
    public void BuildLines_WordsOnDifferentBaselines_FormTwoLines()
    {
        DocumentWord[] words =
        [
            Word("First", 72, 100),
            Word("Second", 72, 140)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal(2, groups.Count);
        Assert.Equal("First", groups[0].Line.Text);
        Assert.Equal("Second", groups[1].Line.Text);
        Assert.NotEqual(groups[0].ParagraphIndex, groups[1].ParagraphIndex);
    }

    [Fact]
    public void BuildLines_TinyWordGap_JoinsWithoutSpace()
    {
        // 间隔 0.2 点，低于绝对下限 0.4 点：属于同一词内部的字距。
        DocumentWord[] words =
        [
            Word("Hel", 72, 100),
            Word("lo", 102.2, 100)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal("Hello", Assert.Single(groups).Line.Text);
    }

    [Fact]
    public void BuildLines_ThreePointGapBetweenWords_InsertsSpace()
    {
        // 10pt 字号下阈值是 max(0.4pt, 1.0pt)：3 点的间隔是真实词间距，
        // 早先 0.35 的比例（3.5pt）会把它判成"连续"，把整句粘成一个词。
        DocumentWord[] words =
        [
            Word("Social", 72, 100),
            Word("scientists", 105, 100)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal("Social scientists", Assert.Single(groups).Line.Text);
    }

    [Fact]
    public void BuildLines_GapExactlyAtScaleThreshold_JoinsWithoutSpace()
    {
        // 10pt × 0.1 = 1.0 点：恰好等于阈值时按"连续"处理（判定是 > 而非 >=）。
        DocumentWord[] words =
        [
            Word("Hel", 72, 100),
            Word("lo", 103, 100)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal("Hello", Assert.Single(groups).Line.Text);
    }

    [Fact]
    public void BuildLines_SmallerFontSize_UsesAbsoluteFloorInsteadOfRatio()
    {
        // 4pt 字号：比例阈值为 0.4 点，与绝对下限相同；0.6 点的间隔必须补空格。
        DocumentWord[] words =
        [
            Word("a", 72, 100, width: 20, height: 4),
            Word("b", 92.6, 100, width: 20, height: 4)
        ];
        var small = new DocumentBlockStyle(4);
        DocumentWord[] styled =
        [
            words[0] with { Style = small },
            words[1] with { Style = small }
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(styled));

        Assert.Equal("a b", Assert.Single(groups).Line.Text);
    }

    [Fact]
    public void BuildLines_LargeWordGap_InsertsSpace()
    {
        DocumentWord[] words =
        [
            Word("Hello", 72, 100),
            Word("world", 120, 100)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal("Hello world", Assert.Single(groups).Line.Text);
    }

    [Fact]
    public void BuildLines_NoWords_ReturnsEmpty()
    {
        Assert.Empty(DocumentTextBlockBuilder.BuildLines(Request([])));
    }

    [Fact]
    public void BuildLines_LineStyle_AggregatesBoldAndMaxFontSize()
    {
        var bold = new DocumentBlockStyle(12, Bold: true);
        DocumentWord[] words =
        [
            new("Big", new ScreenRect(72, 100, 40, 12), bold, false, false),
            new("small", new ScreenRect(120, 100, 40, 10), new DocumentBlockStyle(8), false, false)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        var line = Assert.Single(groups).Line;
        Assert.Equal(12, line.Style.FontSize);
        // 只有 1/2 的词加粗，不构成"整行加粗"。
        Assert.False(line.Style.Bold);
    }

    // ── 行 → 段落 ───────────────────────────────────────────────────────

    [Fact]
    public void BuildLines_CloseLines_ShareParagraphIndex()
    {
        DocumentWord[] words =
        [
            Word("First", 72, 100),
            Word("Second", 72, 112)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal(2, groups.Count);
        Assert.Equal(groups[0].ParagraphIndex, groups[1].ParagraphIndex);
    }

    [Fact]
    public void BuildLines_LinesWithParagraphGap_GetDifferentParagraphIndex()
    {
        // 行距 70 点远超 1.45 倍行高（14.5）：必须是新段落。
        DocumentWord[] words =
        [
            Word("First", 72, 100),
            Word("Second", 72, 180)
        ];

        var groups = DocumentTextBlockBuilder.BuildLines(Request(words));

        Assert.Equal(2, groups.Count);
        Assert.NotEqual(groups[0].ParagraphIndex, groups[1].ParagraphIndex);
    }

    [Fact]
    public void BuildLines_TwoColumnLines_AreSplitAtTheGutterAndNotMerged()
    {
        // 左栏 (40..265) 与右栏 (300..525)，栏缝 265..300；两栏共享基线。
        var columns = new DocumentColumnLayout(
            [
                ScreenRect.FromBounds(0, 0, 265, 842),
                ScreenRect.FromBounds(300, 0, 595, 842)
            ],
            [ScreenRect.FromBounds(265, 0, 300, 842)],
            "词间距检出 2 栏（1 条栏缝）");

        var words = new List<DocumentWord>();
        foreach (var top in new[] { 100.0, 112.0, 124.0, 136.0, 148.0 })
        {
            for (var i = 0; i < 6; i++)
            {
                words.Add(Word($"l{i}", 40 + (i * 38), top, 35));
                words.Add(Word($"r{i}", 300 + (i * 38), top, 35));
            }
        }

        var groups = DocumentTextBlockBuilder.BuildLines(
            Request(words, columns));

        Assert.Equal(10, groups.Count);
        // 左栏 5 行是一段，右栏 5 行是另一段：跨栏不能并进同一段。
        Assert.Equal(
            2,
            groups.Select(group => group.ParagraphIndex).Distinct().Count());
        Assert.Equal(
            Enumerable.Range(0, 5)
                .Select(_ => "l0 l1 l2 l3 l4 l5")
                .Concat(Enumerable.Range(0, 5).Select(_ => "r0 r1 r2 r3 r4 r5")),
            groups.Select(group => group.Line.Text));
    }

    // ── 段落文本拼接 ───────────────────────────────────────────────────

    [Fact]
    public void BuildParagraphText_HyphenatedLineBreak_JoinsTheWord()
    {
        Assert.Equal(
            "including",
            DocumentTextBlockBuilder.BuildParagraphText(["includ-", "ing"]));
    }

    [Fact]
    public void BuildParagraphText_CompoundWordHyphen_IsKept()
    {
        // 连字符后是下一个词的开头（大写 / 非常规断词）时不能吃掉连字符。
        Assert.Equal(
            "state-of-the-art",
            DocumentTextBlockBuilder.BuildParagraphText(["state-", "of-the-art"]));
    }

    [Fact]
    public void BuildParagraphText_HyphenBeforeMathPlaceholder_IsKept()
    {
        Assert.Equal(
            "$\\alpha$-2",
            DocumentTextBlockBuilder.BuildParagraphText(["$\\alpha$-", "2"]));
    }

    [Fact]
    public void BuildParagraphText_CjkLines_DoNotGetSpaceBetween()
    {
        Assert.Equal(
            "本表数据来自器件A。",
            DocumentTextBlockBuilder.BuildParagraphText(["本表数据来自器件", "A。"]));
    }

    [Fact]
    public void BuildParagraphText_LatinLines_GetSpaceBetween()
    {
        Assert.Equal(
            "the measured fidelity",
            DocumentTextBlockBuilder.BuildParagraphText(["the measured", "fidelity"]));
    }

    [Fact]
    public void BuildParagraphText_BlankLines_AreSkipped()
    {
        Assert.Equal(
            "only real text",
            DocumentTextBlockBuilder.BuildParagraphText(
                ["only real", "   ", "", "text"]));
    }

    [Fact]
    public void BuildParagraphText_EmptyInput_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, DocumentTextBlockBuilder.BuildParagraphText([]));
        Assert.Equal(string.Empty, DocumentTextBlockBuilder.BuildParagraphText(["  "]));
    }

    // ── NeedsSpace ─────────────────────────────────────────────────────

    [Theory]
    [InlineData('a', 'b', true)]
    [InlineData('本', 'a', false)]
    [InlineData('a', '本', false)]
    [InlineData('。', 'A', false)]
    [InlineData('(', 'x', false)]
    [InlineData('x', ',', false)]
    [InlineData('x', ' ', false)]
    [InlineData(' ', 'x', false)]
    public void NeedsSpace_FollowsPunctuationAndCjkRules(
        char previous,
        char next,
        bool expected) =>
        Assert.Equal(expected, DocumentTextBlockBuilder.NeedsSpace(previous, next));

    [Theory]
    [InlineData('a', false)]
    [InlineData('中', true)]
    [InlineData('，', true)]
    [InlineData('A', false)]
    public void IsCjk_DistinguishesCjkFromLatin(
        char value,
        bool expected) =>
        Assert.Equal(expected, DocumentTextBlockBuilder.IsCjk(value));
}
