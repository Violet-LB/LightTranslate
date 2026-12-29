using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 图注 / 表注 / 表内说明行的判定：词表、长度与句数上限、几何否决。
/// </summary>
public sealed class DocumentCaptionPolicyTests
{
    private const double BodyFontSize = 10;

    private static ScreenRect Rect(
        double left,
        double top,
        double right,
        double bottom) =>
        ScreenRect.FromBounds(left, top, right, bottom);

    private static DocumentNeighbor Figure(
        double left,
        double top,
        double right,
        double bottom) =>
        new(DocumentBlockKind.Figure, Rect(left, top, right, bottom));

    private static DocumentNeighbor Table(
        double left,
        double top,
        double right,
        double bottom) =>
        new(DocumentBlockKind.Table, Rect(left, top, right, bottom));

    private static CaptionVerdict Classify(
        string text,
        IReadOnlyList<DocumentNeighbor>? neighbors = null,
        double fontSize = BodyFontSize,
        double? bodyFontSize = BodyFontSize) =>
        DocumentCaptionPolicy.Classify(
            text,
            Rect(50, 100, 300, 115),
            fontSize,
            bodyFontSize,
            neighbors);

    // ── 图注正例（无版面信息：Markdown 路径不做几何否决） ──────────────────

    [Fact]
    public void Classify_NumberedFigureCaptionWithoutLayoutInfo_IsFigureCaption()
    {
        var verdict = Classify("Figure 1. A syndrome detection cycle.");

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    [Theory]
    [InlineData("Fig. 2 shows the measured lifetimes.")]
    [InlineData("Fig 2. Measured lifetimes.")]
    [InlineData("Figure 3. Logical error rate versus code distance.")]
    [InlineData("图 3 综合征检测循环。")]
    [InlineData("圖 4 量測結果。")]
    public void Classify_FigurePrefixVariants_AreFigureCaptions(string text)
    {
        var verdict = Classify(text);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    // ── 图注反例 ──────────────────────────────────────────────────────────

    [Fact]
    public void Classify_FigureSentenceWithoutFigureNeighbor_IsNotCaption()
    {
        // 正文里讨论图的句子：有图注前缀，但页面上没有图块，必须退回正文。
        var verdict = Classify(
            "Figure 1 shows that the fidelity is 99.63% for the X gate.",
            [Table(50, 300, 300, 400)]);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Theory]
    [InlineData("Tableau of the measured values is given below.")]
    [InlineData("图表 3 汇总了全部测量结果。")]
    [InlineData("Figured out the reason for the drift.")]
    [InlineData("Tables are listed in the appendix.")]
    public void Classify_PrefixLookalikes_AreNotCaptions(string text)
    {
        var verdict = Classify(text);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_MoreThanFourSentences_IsNotCaption()
    {
        // 上限是 4 句（真实学术图注常见 3–4 句）；这里给 5 句，必须落到正文。
        var verdict = Classify(
            "Figure 1. The fidelity is 99.6%. The readout fidelity is 98.1%. " +
            "The two-qubit gate fidelity is 97.2%. All values come from " +
            "randomized benchmarking. Error bars are one standard deviation.");

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_TextLongerThanCaptionLimit_IsNotCaption()
    {
        var text = "Figure 1. " + new string('x', DocumentCaptionPolicy.MaxCaptionLength);

        var verdict = Classify(text);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_AtCaptionLengthLimit_IsStillFigureCaption()
    {
        // 600 是上限而不是排除线：恰好 600 字符仍按图注处理。
        var prefix = "Figure 1. ";
        var text = prefix + new string(
            'x',
            DocumentCaptionPolicy.MaxCaptionLength - prefix.Length);

        var verdict = Classify(text, [Figure(50, 80, 300, 95)]);

        Assert.Equal(DocumentCaptionPolicy.MaxCaptionLength, text.Length);
        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_AbbreviationPeriodsInCaption_StillCountsAsOneSentence()
    {
        // "e.g." / "Fig." 里的句点在词表与句数统计中都不应当作句末。
        var verdict = Classify(
            "Fig. 1. Lifetime of qubit 1 (e.g. 25 us) measured as a function of flux.",
            [Figure(50, 80, 300, 95)]);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    // ── 图注几何规则：≤48 点且水平重叠 ≥50% ──────────────────────────────

    [Fact]
    public void Classify_FigureCaptionJustBelowFigureWithinDistance_IsFigureCaption()
    {
        // 图块下边界 95，图注上边界 100：间距 5 点，水平完全重叠。
        var verdict = Classify(
            "Figure 1. A syndrome detection cycle.",
            [Figure(50, 40, 300, 95)]);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_FigureCaptionExactlyAtMaxDistance_IsFigureCaption()
    {
        // 间距恰好等于上限 48 点：边界包含。
        var top = 95 + DocumentCaptionPolicy.MaxCaptionDistancePoints;
        var verdict = DocumentCaptionPolicy.Classify(
            "Figure 1. A syndrome detection cycle.",
            Rect(50, top, 300, top + 15),
            BodyFontSize,
            BodyFontSize,
            [Figure(50, 40, 300, 95)]);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_FigureCaptionBeyondMaxDistance_IsNotCaption()
    {
        // 间距 60 点 > 48 点上限，判为正文。
        var verdict = Classify(
            "Figure 1. A syndrome detection cycle.",
            [Figure(50, 10, 300, 40)]);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_FigureCaptionWithoutHorizontalOverlap_IsNotCaption()
    {
        // 图块在页面左半（50..140），图注在右半（250..500）：水平重叠为 0。
        var verdict = DocumentCaptionPolicy.Classify(
            "Figure 1. A syndrome detection cycle.",
            Rect(250, 100, 500, 115),
            BodyFontSize,
            BodyFontSize,
            [Figure(50, 40, 140, 95)]);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_HorizontalOverlapBelowHalf_IsNotCaption()
    {
        // 图块 50..140（宽 90），图注 120..320：重叠 20 点 < 45 点（50%）。
        var verdict = DocumentCaptionPolicy.Classify(
            "Figure 1. A syndrome detection cycle.",
            Rect(120, 100, 320, 115),
            BodyFontSize,
            BodyFontSize,
            [Figure(50, 40, 140, 95)]);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_FigureCaptionAboveFigure_IsFigureCaption()
    {
        // 图注在图上方（有些期刊把图注放在图上方），同样按间距判定。
        var verdict = DocumentCaptionPolicy.Classify(
            "Figure 1. A syndrome detection cycle.",
            Rect(50, 40, 300, 55),
            BodyFontSize,
            BodyFontSize,
            [Figure(50, 60, 300, 200)]);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_EmptyNeighborList_SkipsGeometryVeto()
    {
        // 空数组 = 调用方没有版面信息（Markdown 路径），不得做几何否决。
        var verdict = Classify(
            "Figure 1. A syndrome detection cycle.",
            []);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, verdict.Kind);
    }

    // ── 表注与表内说明行 ─────────────────────────────────────────────────

    [Fact]
    public void Classify_NumberedTableCaption_IsTableCaption()
    {
        var verdict = Classify(
            "Table 1. Device parameters.",
            [Table(50, 120, 500, 300)]);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_TablePrefixWithoutAnyNeighbor_IsStillTableCaption()
    {
        // 表格可能是纯文字构成的（被判成正文），因此表注不因缺少表格邻居而否决。
        var verdict = Classify("Table 2. The nine qubits used in the experiment.");

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableCaption, verdict.Kind);
    }

    [Fact]
    public void Classify_TableCaptionBeyondMaxDistanceFromTable_IsNotCaption()
    {
        var verdict = Classify(
            "Table 1. Device parameters.",
            [Table(50, 10, 500, 40)]);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Theory]
    [InlineData("注：本表数据来自器件 A 与器件 B。")]
    [InlineData("注: 本表数据来自器件 A。")]
    [InlineData("Note. All values are mean ± s.d.")]
    [InlineData("Notes: measured at 10 mK.")]
    [InlineData("Source: Smith et al., Nature 2021.")]
    [InlineData("资料来源：本课题组的测量数据。")]
    public void Classify_TableNotePrefixes_AreTableNotes(string text)
    {
        var verdict = Classify(text);

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableNote, verdict.Kind);
    }

    [Fact]
    public void Classify_MultiSentenceNote_IsStillTableNote()
    {
        // 中文表内说明天然是多句的，句数上限不能把整条表注退化成正文。
        var verdict = Classify(
            "注：本表数据来自器件 A。单位均为 eV。误差条为 ±1σ。样本数 N = 12。");

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableNote, verdict.Kind);
    }

    [Fact]
    public void Classify_LongNoteWithSeveralSentences_IsStillTableNote()
    {
        // 英文表内说明同样常有多句，且含 "s.d." 这类缩写句点。
        var verdict = Classify(
            "Note. All values are mean ± s.d. The range is 0.1-1.0. " +
            "Samples were measured at 10 mK. n = 5 for every device.");

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableNote, verdict.Kind);
    }

    [Fact]
    public void Classify_LongNoteOverLengthLimit_IsNotTableNote()
    {
        // 长度上限仍然生效：600 字符以上的 "注：" 更像被拼进来的正文段落。
        var text = "注：" + new string('x', DocumentCaptionPolicy.MaxCaptionLength);

        var verdict = Classify(text);

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_EmptyOrWhitespaceText_IsNotCaption()
    {
        Assert.False(Classify(string.Empty).IsCaption);
        Assert.False(Classify("   \n ").IsCaption);
    }

    // ── 表内文字判定 ─────────────────────────────────────────────────────

    [Fact]
    public void IsInsideAny_RectInsideTableRegion_IsTrue()
    {
        ScreenRect[] regions = [Rect(50, 100, 500, 300)];

        Assert.True(DocumentCaptionPolicy.IsInsideAny(
            Rect(60, 120, 200, 140),
            regions));
    }

    [Fact]
    public void IsInsideAny_RectExceedingRegion_IsFalse()
    {
        ScreenRect[] regions = [Rect(50, 100, 500, 300)];

        // 右侧超出区域 40 点，远大于 1.5 点容差。
        Assert.False(DocumentCaptionPolicy.IsInsideAny(
            Rect(60, 120, 540, 140),
            regions));
    }

    [Fact]
    public void IsInsideAny_NullOrEmptyRegions_IsFalse()
    {
        Assert.False(DocumentCaptionPolicy.IsInsideAny(Rect(0, 0, 10, 10), null));
        Assert.False(DocumentCaptionPolicy.IsInsideAny(Rect(0, 0, 10, 10), []));
    }

    [Fact]
    public void IsInsideAny_RectOnRegionEdgeWithinTolerance_IsTrue()
    {
        ScreenRect[] regions = [Rect(50, 100, 500, 300)];

        // 只超出 1 点，属于框线粗细带来的正常误差。
        Assert.True(DocumentCaptionPolicy.IsInsideAny(
            Rect(49, 120, 501, 140),
            regions));
    }

    // ── 词表辅助方法（只看前缀，不看几何与长度） ─────────────────────────

    [Theory]
    [InlineData("Figure 1. x", true)]
    [InlineData("  Figure 2 — y", true)]
    [InlineData("图 3 结果", true)]
    [InlineData("Tableau", false)]
    [InlineData("图表 3", false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    public void HasFigurePrefix_LooksOnlyAtTheWordList(
        string text,
        bool expected) =>
        Assert.Equal(expected, DocumentCaptionPolicy.HasFigurePrefix(text));

    [Theory]
    [InlineData("Table 1. x", true)]
    [InlineData("Tables 2-3 list y", true)]
    [InlineData("表 4 器件参数", true)]
    [InlineData("Tables are listed below.", false)]
    [InlineData("Tab. 2. parameters", true)]
    [InlineData("", false)]
    public void HasTablePrefix_LooksOnlyAtTheWordList(
        string text,
        bool expected) =>
        Assert.Equal(expected, DocumentCaptionPolicy.HasTablePrefix(text));

    [Fact]
    public void ClassifyText_LongNoteWithoutLayout_IsTableNote()
    {
        // ClassifyText 是单列流水线（Markdown / 表格单元格），不做长度与句数判定。
        var verdict = DocumentCaptionPolicy.ClassifyText(
            "Note. " + new string('x', 700));

        Assert.True(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.TableNote, verdict.Kind);
    }

    [Fact]
    public void ClassifyText_BodySentence_IsNotCaption()
    {
        var verdict = DocumentCaptionPolicy.ClassifyText(
            "The measured fidelity is 99.63% for the X gate.");

        Assert.False(verdict.IsCaption);
        Assert.Equal(DocumentBlockKind.Body, verdict.Kind);
    }

    [Fact]
    public void Classify_AbbreviationsDoNotPushCaptionOverTheSentenceLimit()
    {
        // "s.d." / "e.g." 里的句点若被算成句末，正常表注会被句数上限踢成正文。
        var note = Classify(
            "Note. All values are mean ± s.d. The range is 0.1-1.0. n = 5.");
        var caption = Classify(
            "Fig. 1. Lifetime of qubit 1 (e.g. 25 us) versus flux.");

        Assert.True(note.IsCaption);
        Assert.Equal(DocumentBlockKind.TableNote, note.Kind);
        Assert.True(caption.IsCaption);
        Assert.Equal(DocumentBlockKind.FigureCaption, caption.Kind);
    }
}
