using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 块类型判定：顺序固定为 代码 → 表格区域 → 图注/表注 → 公式 → 参考文献 → 标题 → 列表 → 正文。
/// </summary>
public sealed class DocumentBlockClassifierTests
{
    private const double BodyFontSize = 10;

    private static ScreenRect Rect(
        double left = 72,
        double top = 100,
        double right = 520,
        double bottom = 115) =>
        ScreenRect.FromBounds(left, top, right, bottom);

    private static DocumentBlockClassificationRequest Request(
        string text,
        DocumentBlockStyle? style = null,
        IReadOnlyList<DocumentTableRegion>? tableRegions = null,
        IReadOnlyList<DocumentNeighbor>? neighbors = null,
        double bodyFontSize = BodyFontSize,
        ScreenRect? rect = null) =>
        new(
            1,
            text,
            rect ?? Rect(),
            style ?? new DocumentBlockStyle(BodyFontSize),
            DocumentColumnLayout.Single,
            tableRegions ?? [],
            neighbors ?? [],
            bodyFontSize,
            PageWidth: 595);

    private static DocumentTableRegion TableRegion(
        double top = 90,
        double bottom = 400) =>
        new(Rect(40, top, 560, bottom), "框线规则：2 条横线 / 0 条竖线", 1);

    private static DocumentNeighbor FigureNeighbor(
        double bottom = 95,
        double left = 40,
        double right = 560) =>
        new(DocumentBlockKind.Figure, Rect(left, 20, right, bottom));

    // ── ① 代码 ─────────────────────────────────────────────────────────

    [Fact]
    public void Classify_MonospaceStyle_IsCode()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("for i in range(10):", new DocumentBlockStyle(9, Monospace: true)));

        Assert.Equal(DocumentBlockKind.Code, kind);
    }

    [Fact]
    public void Classify_MonospaceInsideTableRegion_IsStillCode()
    {
        // 代码优先于表格：三线表里的伪代码不能因为落在表格区域里就变 Table。
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "SELECT * FROM qubits;",
                new DocumentBlockStyle(9, Monospace: true),
                [TableRegion()]));

        Assert.Equal(DocumentBlockKind.Code, kind);
    }

    // ── ② 表格区域 ──────────────────────────────────────────────────────

    [Fact]
    public void Classify_BlockInsideTableRegion_IsTable()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("Qubit T1(us) T2(us)", tableRegions: [TableRegion()]));

        Assert.Equal(DocumentBlockKind.Table, kind);
    }

    [Fact]
    public void Classify_BlockInsideTableRegion_PrecedesCaptionRule()
    {
        // 表格区域判定在词表之前：表内的 "Table 1." 行仍然属于表格数据。
        var kind = DocumentBlockClassifier.Classify(
            Request("Table 1. Device parameters.", tableRegions: [TableRegion()]));

        Assert.Equal(DocumentBlockKind.Table, kind);
    }

    [Fact]
    public void Classify_BlockPartlyOutsideTableRegion_IsNotTable()
    {
        // 只有"整块被包含"才算表内文字，容差 1.5 点。
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "The fidelity is 99.63% for the X gate.",
                tableRegions: [TableRegion()],
                rect: Rect(72, 380, 520, 420)));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_TextOnTableRegionEdgeWithinTolerance_IsTable()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "Q1 25.1 30.2",
                tableRegions: [TableRegion(bottom: 400)],
                rect: Rect(41, 120, 559, 140)));

        Assert.Equal(DocumentBlockKind.Table, kind);
    }

    // ── ③ 图注 / 表注 ──────────────────────────────────────────────────

    [Fact]
    public void Classify_FigureCaptionNextToFigure_IsFigureCaption()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "Figure 1. A syndrome detection cycle.",
                neighbors: [FigureNeighbor()],
                rect: Rect(40, 100, 560, 115)));

        Assert.Equal(DocumentBlockKind.FigureCaption, kind);
    }

    [Fact]
    public void Classify_FigureSentenceWithoutFigureNeighbor_IsBody()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "Figure 1 shows that the fidelity is 99.63% for the X gate.",
                neighbors: [new DocumentNeighbor(DocumentBlockKind.Table, Rect(40, 300, 560, 400))]));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_TableCaptionWithTableNeighbor_IsTableCaption()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "Table 1. Device parameters.",
                neighbors:
                [
                    new DocumentNeighbor(
                        DocumentBlockKind.Table,
                        Rect(40, 100, 560, 115))
                ]));

        Assert.Equal(DocumentBlockKind.TableCaption, kind);
    }

    [Fact]
    public void Classify_TableNote_IsTableNote()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("注：本表数据来自器件 A。"));

        Assert.Equal(DocumentBlockKind.TableNote, kind);
    }

    [Fact]
    public void Classify_FigureCaptionPrecedesFormulaRule()
    {
        // "Fig. 1." 里含句点与数字，不能被公式规则抢走。
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "Figure 1. T1 = 25 us and T2 = 30 us.",
                neighbors: [FigureNeighbor()],
                rect: Rect(40, 100, 560, 115)));

        Assert.Equal(DocumentBlockKind.FigureCaption, kind);
    }

    // ── ④ 公式 ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("T1 ≈ 25 us ± 1 us")]
    [InlineData("α + β ≥ γ")]
    [InlineData("Δ = ∑ x_i - μ")]
    public void Classify_ShortMathLine_IsFormula(string text)
    {
        var kind = DocumentBlockClassifier.Classify(Request(text));

        Assert.Equal(DocumentBlockKind.Formula, kind);
    }

    [Fact]
    public void Classify_SingleMathSymbolFormula_BelowBodyFontSize_IsFormula()
    {
        // 只有 1 个数学符号时，公式规则要求字号明显小于正文且不以句点收尾。
        var kind = DocumentBlockClassifier.Classify(
            Request("E = m c^2", new DocumentBlockStyle(9)));

        Assert.Equal(DocumentBlockKind.Formula, kind);
    }

    [Fact]
    public void Classify_EqualsSignLineAtBodyFontSize_IsFormula()
    {
        // 强算子（=）出现即认为公式，不受字号影响："E = m c^2" 无论正文字号还是小字号
        // 都必须被跳过翻译（原判据要求"字号明显小于正文"，同一行在两种字号下结论不一致）。
        var kind = DocumentBlockClassifier.Classify(Request("E = m c^2"));

        Assert.Equal(DocumentBlockKind.Formula, kind);
    }

    [Fact]
    public void SmallStudyWithASampleCountStaysTranslatable()
    {
        foreach (var paragraph in new[]
        {
            "We train with a batch size of 128 sequences (128 × 256 tokens = 32,768 tokens per batch).",
            "The study included all eligible visits (n = 524) from the validation set.",
            "本次实验共使用 n = 25 个独立样本。"
        })
            Assert.Equal(DocumentBlockKind.Body, DocumentBlockClassifier.Classify(Request(paragraph)));
    }

    [Fact]
    public void Classify_ProseLineWithUnitSymbols_IsNotFormula()
    {
        // 实测真实正文行：只有 ± 与 − 两个"弱符号"、字号等于正文、以句点收尾 → 必须翻译。
        var kind = DocumentBlockClassifier.Classify(
            Request("0.12 ± 0.03%, under a repetition rate of (380ns)−1 for the composite operation."));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_LongMathParagraphWithSentences_IsNotFormula()
    {
        var text =
            "The estimator uses α and β to bound the error. It then reports " +
            "the median over all runs, which is compared against the baseline.";

        var kind = DocumentBlockClassifier.Classify(Request(text));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_SingleMathSymbolInBodyText_IsNotFormula()
    {
        // 只有 1 个数学符号、字号等于正文、且以句点收尾：判为正文。
        var kind = DocumentBlockClassifier.Classify(
            Request("The mean value is 25 us."));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_FormulaRulePrecedesReferenceRule()
    {
        // "[1] x = α + β" 同时像参考文献与公式，公式优先。
        var kind = DocumentBlockClassifier.Classify(Request("[1] x = α + β"));

        Assert.Equal(DocumentBlockKind.Formula, kind);
    }

    // ── ⑤ 参考文献 ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("[12] Smith, J. et al. Nature 2021.")]
    [InlineData("(3) Google Quantum AI, Nature 2023.")]
    [InlineData("12. Smith J., et al. Nature 2021.")]
    public void Classify_BracketedReferenceEntry_IsReference(string text)
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(text, new DocumentBlockStyle(9), bodyFontSize: 10));

        Assert.Equal(DocumentBlockKind.Reference, kind);
    }

    [Fact]
    public void Classify_NumberedSectionTitle_IsNotSwallowedByReferenceRule()
    {
        // "1. Introduction" 与 "[1] Smith…" 的前缀部分同形，但前者是章节标题。
        var kind = DocumentBlockClassifier.Classify(
            Request("1. Introduction", new DocumentBlockStyle(9), bodyFontSize: 10));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    [Fact]
    public void Classify_NumberedChineseSectionTitle_IsNotReference()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("1. 引言", new DocumentBlockStyle(9), bodyFontSize: 10));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    [Fact]
    public void Classify_ReferenceLikeTextAtBodyFontSize_IsNotReference()
    {
        // 字号不小于正文的 "12. Smith…" 更可能是列表项，不是参考文献条目。
        var kind = DocumentBlockClassifier.Classify(
            Request("12. Smith J., et al. Nature 2021.", new DocumentBlockStyle(10)));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    // ── ⑥ 标题 ─────────────────────────────────────────────────────────

    [Fact]
    public void Classify_TextLargerThanBodyFont_IsHeading()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("3. Method", new DocumentBlockStyle(14)));

        Assert.Equal(DocumentBlockKind.Heading, kind);
    }

    [Fact]
    public void Classify_HeadingPrecedesReferenceRule_ForBracketedNumberedSection()
    {
        // 字号达标题门槛时，"[1] Overview" 应当是标题而不是参考文献。
        var kind = DocumentBlockClassifier.Classify(
            Request("[1] Overview", new DocumentBlockStyle(14)));

        Assert.Equal(DocumentBlockKind.Heading, kind);
    }

    [Fact]
    public void Classify_LargeFontBodyParagraph_IsNotHeading()
    {
        var text = new string('x', 240);

        var kind = DocumentBlockClassifier.Classify(
            Request(text, new DocumentBlockStyle(14)));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_ManySentencesAtHeadingFont_IsNotHeading()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(
                "First point. Second point. Third point. Fourth point.",
                new DocumentBlockStyle(14)));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_UnknownBodyFontSize_IsNeverAHeading()
    {
        // 取不到正文字号时字号门槛全部失效：绝不能因为"字号看起来大"就当成标题，
        // 否则整篇文档的所有块都会变成标题。"3. Method" 退化成列表项是可接受的。
        var kind = DocumentBlockClassifier.Classify(
            Request("3. Method", new DocumentBlockStyle(14), bodyFontSize: 0));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    // ── ⑦ 列表 ─────────────────────────────────────────────────────────

    [Theory]
    [InlineData("- first item")]
    [InlineData("• second item")]
    [InlineData("1) numbered item")]
    [InlineData("a) lettered item")]
    [InlineData("iv) roman item")]
    public void Classify_BulletLines_AreListItems(string text)
    {
        var kind = DocumentBlockClassifier.Classify(
            Request(text, new DocumentBlockStyle(9)));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    [Fact]
    public void Classify_BulletLineAtHeadingFont_IsBody()
    {
        // 字号超过正文 1.1 倍的 "•" 行不算列表项。
        var kind = DocumentBlockClassifier.Classify(
            Request("• first item", new DocumentBlockStyle(12)));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_BulletRulePrecedesBodyFallback()
    {
        var kind = DocumentBlockClassifier.Classify(Request("• item", new DocumentBlockStyle(9)));

        Assert.Equal(DocumentBlockKind.ListItem, kind);
    }

    // ── ⑧ 正文与边界 ────────────────────────────────────────────────────

    [Fact]
    public void Classify_PlainParagraph_IsBody()
    {
        var kind = DocumentBlockClassifier.Classify(
            Request("The measured fidelity is 99.63% for the X gate."));

        Assert.Equal(DocumentBlockKind.Body, kind);
    }

    [Fact]
    public void Classify_EmptyText_IsBody()
    {
        Assert.Equal(
            DocumentBlockKind.Body,
            DocumentBlockClassifier.Classify(Request("   ")));
    }

    // ── 不翻译类型与原因 ────────────────────────────────────────────────

    [Theory]
    [InlineData(DocumentBlockKind.Table, true)]
    [InlineData(DocumentBlockKind.Figure, true)]
    [InlineData(DocumentBlockKind.Code, true)]
    [InlineData(DocumentBlockKind.Formula, true)]
    [InlineData(DocumentBlockKind.Reference, true)]
    [InlineData(DocumentBlockKind.Body, false)]
    [InlineData(DocumentBlockKind.Heading, false)]
    [InlineData(DocumentBlockKind.ListItem, false)]
    [InlineData(DocumentBlockKind.FigureCaption, false)]
    [InlineData(DocumentBlockKind.TableCaption, false)]
    [InlineData(DocumentBlockKind.TableNote, false)]
    [InlineData(DocumentBlockKind.Quote, false)]
    [InlineData(DocumentBlockKind.Title, false)]
    public void IsSkipped_OnlyCoversNonTranslatableKinds(
        DocumentBlockKind kind,
        bool expected) =>
        Assert.Equal(expected, DocumentBlockClassifier.IsSkipped(kind));

    [Theory]
    [InlineData(DocumentBlockKind.Table, "表格数据不翻译")]
    [InlineData(DocumentBlockKind.Figure, "图片不翻译")]
    [InlineData(DocumentBlockKind.Code, "代码块不翻译")]
    [InlineData(DocumentBlockKind.Formula, "公式不翻译")]
    [InlineData(DocumentBlockKind.Reference, "参考文献条目不翻译")]
    [InlineData(DocumentBlockKind.Body, "")]
    public void SkipReasonFor_ExplainsEverySkippedKind(
        DocumentBlockKind kind,
        string expected) =>
        Assert.Equal(expected, DocumentBlockClassifier.SkipReasonFor(kind));
}
