using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// Markdown 解析 → 写回：表格 / 代码围栏 / 图片语法逐字不变，图注表注可翻译，
/// 「仅译文」与「双语」两个档位的内容差异。
/// </summary>
public sealed class MarkdownDocumentRoundTripTests
{
    private static DocumentLayout Parse(string markdown) =>
        MarkdownDocumentParser.Parse(markdown, @"C:\docs\paper.md", 1234);

    private static DocumentBlock BlockOf(DocumentLayout layout, string text) =>
        layout.Blocks.First(block =>
            block.Text.Contains(text, StringComparison.Ordinal));

    /// <summary>把某个块标记为已翻译，返回新布局。</summary>
    private static DocumentLayout Translated(
        DocumentLayout layout,
        string sourceFragment,
        string translation)
    {
        var block = BlockOf(layout, sourceFragment);
        return layout.WithBlocks(
        [
            block with
            {
                Translation = translation,
                Status = DocumentBlockStatus.Done
            }
        ]);
    }

    // ── 解析：块类型 ───────────────────────────────────────────────────

    [Fact]
    public void Parse_TitleAndHeading_UsesFirstLevelOneHeadingAsTitle()
    {
        var layout = Parse("# Quantum Error Correction\n\n## 3. Method\n\nBody text.\n");

        Assert.Equal("Quantum Error Correction", layout.Title);
        Assert.Equal(DocumentKind.Markdown, layout.Kind);
        Assert.Equal(1234, layout.SourceLength);
        Assert.Equal(2, layout.Blocks.Count(block => block.Kind == DocumentBlockKind.Heading));
    }

    [Fact]
    public void Parse_FallsBackToFileNameWhenNoHeading()
    {
        var layout = Parse("Just a paragraph.\n");

        Assert.Equal("paper", layout.Title);
    }

    [Fact]
    public void Parse_EmptyDocument_AddsWarning()
    {
        var layout = Parse("\n\n   \n");

        Assert.Empty(layout.Blocks);
        Assert.Single(layout.Warnings);
        Assert.Contains("没有解析出可读内容", layout.Warnings[0]);
    }

    [Fact]
    public void Parse_CodeFence_IsSkippedAndKeepsLanguage()
    {
        var layout = Parse("```csharp\nvar x = 1;\n```\n");

        var code = Assert.Single(
            layout.Blocks.Where(block => block.Kind == DocumentBlockKind.Code));
        Assert.StartsWith("```csharp", code.Text, StringComparison.Ordinal);
        Assert.Contains("var x = 1;", code.Text, StringComparison.Ordinal);
        Assert.False(code.IsTranslatable);
        Assert.Equal(DocumentBlockStatus.Skipped, code.Status);
        Assert.Equal("代码块不翻译", code.SkipReason);
    }

    [Fact]
    public void Parse_PipeTable_BecomesTableBlockWithRegion()
    {
        var layout = Parse("| Qubit | T1 |\n|---|---|\n| Q1 | 25.1 |\n");

        var table = Assert.Single(
            layout.Blocks.Where(block => block.Kind == DocumentBlockKind.Table));
        Assert.Equal(DocumentBlockStatus.Skipped, table.Status);
        Assert.Equal(DocumentBlockKind.Table, table.Kind);
    }

    [Fact]
    public void Parse_ConsecutiveTableRows_StayOneTableBlock()
    {
        // 表格行之间不能因为省略前导竖线被拆成"表格 + 正文"。
        var layout = Parse(
            "| Qubit | T1 |\n|---|---|\n| Q1 | 25.1 |\n| Q2 | 31.4 |\n");

        var table = Assert.Single(
            layout.Blocks.Where(block => block.Kind == DocumentBlockKind.Table));
        Assert.Contains("| Q2 | 31.4 |", table.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_ImageLine_BecomesFigureKeepingSyntax()
    {
        var layout = Parse("![Figure 1](fig1.png)\n");

        var figure = Assert.Single(
            layout.Blocks.Where(block => block.Kind == DocumentBlockKind.Figure));
        Assert.Equal("![Figure 1](fig1.png)", figure.Text);
        Assert.False(figure.IsTranslatable);
    }

    [Fact]
    public void Parse_CaptionRightAfterImage_IsFigureCaption()
    {
        var layout = Parse("![Figure 1](fig1.png)\nFigure 1. A syndrome detection cycle.\n");

        Assert.Contains(
            layout.Blocks,
            block => block.Kind == DocumentBlockKind.FigureCaption);
    }

    [Fact]
    public void Parse_FigureSentenceWithoutPrecedingImage_IsBody()
    {
        // Markdown 没有版面信息，"Figure 1 shows…" 这种正文句子不能当图注。
        var layout = Parse("Figure 1 shows that the fidelity is 99.63%.\n");

        var body = Assert.Single(layout.Blocks);
        Assert.Equal(DocumentBlockKind.Body, body.Kind);
    }

    [Fact]
    public void Parse_TableCaptionAndNote_AreTranslatable()
    {
        var layout = Parse(
            "Table 1. Device parameters.\n\n注：本表数据来自器件 A。\n");

        Assert.Contains(
            layout.Blocks,
            block => block.Kind == DocumentBlockKind.TableCaption);
        Assert.Contains(
            layout.Blocks,
            block => block.Kind == DocumentBlockKind.TableNote);
        Assert.Equal(2, layout.TranslatableBlocks.Count());
    }

    [Fact]
    public void Parse_BulletLines_AreListItems()
    {
        var layout = Parse("- first item\n- second item\n");

        Assert.Equal(2, layout.Blocks.Count(block =>
            block.Kind == DocumentBlockKind.ListItem));
    }

    [Fact]
    public void Parse_QuoteBlock_IsQuote()
    {
        var layout = Parse("> quoted line\n");

        var quote = Assert.Single(layout.Blocks);
        Assert.Equal(DocumentBlockKind.Quote, quote.Kind);
        Assert.Equal("quoted line", quote.Text);
    }

    [Fact]
    public void Parse_BlockIdsAndHashes_AreStableAcrossCalls()
    {
        const string markdown = "# Title\n\nBody paragraph.\n";

        var first = Parse(markdown);
        var second = Parse(markdown);

        Assert.Equal(
            first.Blocks.Select(block => block.Id),
            second.Blocks.Select(block => block.Id));
        Assert.Equal(
            first.Blocks.Select(block => block.SourceHash),
            second.Blocks.Select(block => block.SourceHash));
    }

    // ── 写回：逐字保留 ─────────────────────────────────────────────────

    [Fact]
    public void Write_Bilingual_KeepsTableSyntaxVerbatim()
    {
        const string table = "| Qubit | T1 |\n|---|---|\n| Q1 | 25.1 |";
        var layout = Parse(table + "\n");
        var translated = Translated(
            layout,
            "Qubit",
            "表 1. 器件参数。");

        var output = MarkdownDocumentWriter.Write(
            translated,
            DocumentExportContent.Bilingual);

        Assert.Contains(table, output, StringComparison.Ordinal);
        // 表格译文以引用行附加，且不改动表格本身。
        Assert.Contains("> 表 1. 器件参数。", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Bilingual_KeepsCodeFenceBodyAndClosesIt()
    {
        var layout = Parse("```csharp\nvar x = 1;\n```\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        Assert.Contains("```csharp\nvar x = 1;\n```", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_TildeFence_ClosesWithTildeFence()
    {
        var layout = Parse("~~~python\nprint(1)\n~~~\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        Assert.Contains("~~~python\nprint(1)\n~~~", output, StringComparison.Ordinal);
        Assert.DoesNotContain("```", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Bilingual_KeepsImageSyntaxVerbatim()
    {
        var layout = Parse("![Figure 1](fig1.png)\nFigure 1. Cycle.\n");
        var translated = Translated(layout, "Figure 1. Cycle.", "图 1. 循环。");

        var output = MarkdownDocumentWriter.Write(
            translated,
            DocumentExportContent.Bilingual);

        Assert.Contains("![Figure 1](fig1.png)", output, StringComparison.Ordinal);
        Assert.Contains("> Figure 1. Cycle.", output, StringComparison.Ordinal);
        Assert.Contains("图 1. 循环。", output, StringComparison.Ordinal);
    }

    [Fact]
    public void DisplayMathFencesAndEnvironmentsAreSkippedAndRoundTripVerbatim()
    {
        string[] formulas =
        [
            "```math\n\\frac{1}{2}\n```",
            "~~~latex\n\\sqrt{d_k}\n~~~",
            "\\begin{aligned}\ny &= a+b\\\\\ny &= c\n\\end{aligned}",
            @"\begin{equation}\boxed{x_i}\end{equation}"
        ];
        var input = "Before.\n" + string.Join("\n", formulas) + "\nAfter.";
        var layout = Parse(input);
        var equations = layout.Blocks.Where(b => b.Kind == DocumentBlockKind.Formula).ToArray();
        Assert.Equal(4, equations.Length);
        Assert.Equal(formulas, equations.Select(e => e.Text));
        Assert.All(equations, e => Assert.False(e.IsTranslatable));
        Assert.Equal(2, layout.Blocks.Count(b => b.IsTranslatable));
        var output = MarkdownDocumentWriter.Write(layout, DocumentExportContent.Bilingual);
        Assert.All(formulas, f => Assert.Contains(f, output));
        Assert.DoesNotContain("$$", output);
    }

    [Fact]
    public void NonMathFencesAndUnclosedEnvironmentsStillKeepTheirOriginalContent()
    {
        var layout = Parse("```python\nvalue='$x$'\n```\n\n\\begin{document}\nBody.\n\\end{document}\n\n```math\nx + y");
        Assert.Equal(2, layout.Blocks.Count(b => b.Kind == DocumentBlockKind.Code));
        Assert.DoesNotContain(layout.Blocks, b => b.Kind == DocumentBlockKind.Formula);
    }

    [Fact]
    public void Write_FormulaBlock_KeepsMathVerbatim()
    {
        var layout = Parse("Body.\n");
        var formula = layout.Blocks[0] with
        {
            Kind = DocumentBlockKind.Formula,
            Text = "T1 = 25 us"
        };
        var withFormula = layout.WithBlocks([formula]);

        var output = MarkdownDocumentWriter.Write(
            withFormula,
            DocumentExportContent.Bilingual);

        Assert.Contains("$$\nT1 = 25 us\n$$", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ReferenceBlocks_StayUnchangedAndUnpaired()
    {
        var layout = Parse("[12] Smith, J. et al. Nature 2021.\n");
        var reference = layout.Blocks[0] with
        {
            Kind = DocumentBlockKind.Reference,
            Translation = "（不应出现）",
            Status = DocumentBlockStatus.Done
        };

        var output = MarkdownDocumentWriter.Write(
            layout.WithBlocks([reference]),
            DocumentExportContent.Bilingual);

        Assert.Contains("[12] Smith, J. et al. Nature 2021.", output, StringComparison.Ordinal);
        Assert.DoesNotContain("（不应出现）", output, StringComparison.Ordinal);
    }

    // ── 写回：两个档位 ─────────────────────────────────────────────────

    [Fact]
    public void Write_TranslationOnly_DropsSourceParagraphAndKeepsTranslation()
    {
        var layout = Parse("The readout is benchmarked by integrating the signal.\n");
        var translated = Translated(
            layout,
            "benchmarked",
            "读出性能通过对读出信号积分来评测。");

        var output = MarkdownDocumentWriter.Write(
            translated,
            DocumentExportContent.TranslationOnly);

        Assert.Contains("读出性能通过对读出信号积分来评测。", output, StringComparison.Ordinal);
        Assert.DoesNotContain("benchmarked", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Bilingual_ContainsBothSourceAndTranslation()
    {
        var layout = Parse("The readout is benchmarked by integrating the signal.\n");
        var translated = Translated(
            layout,
            "benchmarked",
            "读出性能通过对读出信号积分来评测。");

        var output = MarkdownDocumentWriter.Write(
            translated,
            DocumentExportContent.Bilingual);

        Assert.Contains("benchmarked", output, StringComparison.Ordinal);
        Assert.Contains("读出性能通过对读出信号积分来评测。", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_TranslationOnly_KeepsSourceForUntranslatedBlock()
    {
        // 没有译文的块在"只看译文"档里保留原文，否则用户会以为文档缺内容。
        var layout = Parse("The readout is benchmarked by integrating the signal.\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.TranslationOnly);

        Assert.Contains("benchmarked", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Bilingual_UntranslatedBlock_KeepsOnlySource()
    {
        var layout = Parse("The readout is benchmarked by integrating the signal.\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        Assert.Contains("benchmarked", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_Heading_KeepsHeadingLevel()
    {
        var layout = Parse("## 3. Method\n");
        var translated = Translated(layout, "3. Method", "3. 方法");

        var output = MarkdownDocumentWriter.Write(
            translated,
            DocumentExportContent.Bilingual);

        Assert.Contains("## 3. Method", output, StringComparison.Ordinal);
        Assert.Contains("3. 方法", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_SecondLevelHeading_IsEmittedAsSecondLevel()
    {
        var layout = Parse("### Results\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        // 标题级别现在会原样保留（由 DocumentBlockStyle.Level 承载）。
        Assert.Contains("### Results", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Write_ResultEndsWithSingleNewline()
    {
        var layout = Parse("Body.\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        Assert.EndsWith("\n", output, StringComparison.Ordinal);
        Assert.False(
            output.EndsWith("\n\n", StringComparison.Ordinal),
            "末尾不应有多余空行");
    }

    // ── 往返：解析 → 写回 → 再解析 ────────────────────────────────────

    [Fact]
    public void RoundTrip_CodeTableAndImage_SurviveReparsing()
    {
        const string markdown =
            "# Paper\n\n"
            + "```csharp\nvar x = 1;\n```\n\n"
            + "| Qubit | T1 |\n|---|---|\n| Q1 | 25.1 |\n\n"
            + "![Figure 1](fig1.png)\n"
            + "Figure 1. Cycle.\n\n"
            + "Body paragraph text.\n";

        var first = Parse(markdown);
        var written = MarkdownDocumentWriter.Write(
            first,
            DocumentExportContent.Bilingual);
        var second = Parse(written);

        Assert.Contains("```csharp\nvar x = 1;\n```", written, StringComparison.Ordinal);
        Assert.Contains("| Qubit | T1 |", written, StringComparison.Ordinal);
        Assert.Contains("![Figure 1](fig1.png)", written, StringComparison.Ordinal);

        Assert.Equal(
            first.Blocks.Count(block => block.Kind == DocumentBlockKind.Code),
            second.Blocks.Count(block => block.Kind == DocumentBlockKind.Code));
        Assert.Equal(
            first.Blocks.Count(block => block.Kind == DocumentBlockKind.Table),
            second.Blocks.Count(block => block.Kind == DocumentBlockKind.Table));
        Assert.Equal(
            first.Blocks.Count(block => block.Kind == DocumentBlockKind.Figure),
            second.Blocks.Count(block => block.Kind == DocumentBlockKind.Figure));
        Assert.Equal(
            first.Blocks.Count(block => block.Kind == DocumentBlockKind.FigureCaption),
            second.Blocks.Count(block => block.Kind == DocumentBlockKind.FigureCaption));
    }

    [Fact]
    public void RoundTrip_CrlfInput_NormalizesToLf()
    {
        var layout = Parse("Body one.\r\nBody two.\r\n");

        var output = MarkdownDocumentWriter.Write(
            layout,
            DocumentExportContent.Bilingual);

        Assert.DoesNotContain('\r', output);
    }
}
