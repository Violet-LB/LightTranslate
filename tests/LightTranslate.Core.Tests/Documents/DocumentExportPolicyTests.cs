using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 导出档位、文件命名与扩展名反推格式。默认必须是 PDF。
/// </summary>
public sealed class DocumentExportPolicyTests
{
    [Fact]
    public void DefaultFormat_IsPdf()
    {
        Assert.Equal(DocumentExportFormat.Pdf, DocumentExportPolicy.DefaultFormat);
        Assert.Equal(".pdf", DocumentExportPolicy.DefaultExtension);
        Assert.Equal(".md", DocumentExportPolicy.MarkdownExtension);
    }

    [Theory]
    [InlineData(DocumentExportFormat.Pdf, ".pdf")]
    [InlineData(DocumentExportFormat.Markdown, ".md")]
    public void ExtensionFor_MatchesTheFormat(
        DocumentExportFormat format,
        string expected) =>
        Assert.Equal(expected, DocumentExportPolicy.ExtensionFor(format));

    [Theory]
    [InlineData(DocumentExportFormat.Pdf, "PDF")]
    [InlineData(DocumentExportFormat.Markdown, "Markdown")]
    public void Describe_UsesChineseIndependentLabels(
        DocumentExportFormat format,
        string expected) =>
        Assert.Equal(expected, DocumentExportPolicy.Describe(format));

    [Theory]
    [InlineData(@"C:\docs\paper.pdf", ".pdf")]
    [InlineData(@"C:\docs\paper.PDF", ".pdf")]
    [InlineData(@"C:\docs\paper.md", ".md")]
    [InlineData(@"C:\docs\paper.MD", ".md")]
    [InlineData(@"C:\docs\paper.markdown", ".markdown")]
    [InlineData(@"C:\docs\paper", "")]
    public void FormatFromPath_OnlyMarkdownExtensionIsMarkdown(
        string path,
        string _)
    {
        var expected = path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            ? DocumentExportFormat.Markdown
            : DocumentExportFormat.Pdf;

        Assert.Equal(expected, DocumentExportPolicy.FormatFromPath(path));
    }

    [Fact]
    public void FormatFromPath_UnknownExtension_FallsBackToPdf()
    {
        Assert.Equal(
            DocumentExportFormat.Pdf,
            DocumentExportPolicy.FormatFromPath(@"C:\docs\paper.docx"));
        Assert.Equal(
            DocumentExportFormat.Pdf,
            DocumentExportPolicy.FormatFromPath(string.Empty));
    }

    [Theory]
    [InlineData(@"C:\docs\paper.pdf", DocumentExportFormat.Pdf, DocumentExportContent.Bilingual, "paper.bilingual.pdf")]
    [InlineData(@"C:\docs\paper.pdf", DocumentExportFormat.Pdf, DocumentExportContent.TranslationOnly, "paper.zh.pdf")]
    [InlineData(@"C:\docs\paper.pdf", DocumentExportFormat.Markdown, DocumentExportContent.TranslationOnly, "paper.zh.md")]
    [InlineData(@"C:\docs\paper.pdf", DocumentExportFormat.Markdown, DocumentExportContent.Bilingual, "paper.bilingual.md")]
    public void SuggestFileName_UsesContentSuffixAndFormatExtension(
        string sourcePath,
        DocumentExportFormat format,
        DocumentExportContent content,
        string expected) =>
        Assert.Equal(
            expected,
            DocumentExportPolicy.SuggestFileName(sourcePath, format, content));

    [Fact]
    public void SuggestFileName_PathWithoutFileName_FallsBackToDocument()
    {
        Assert.Equal(
            "document.zh.pdf",
            DocumentExportPolicy.SuggestFileName(
                @"C:\docs\",
                DocumentExportFormat.Pdf,
                DocumentExportContent.TranslationOnly));
    }

    [Fact]
    public void SuggestFileName_WindowsIllegalCharactersAreNotIntroduced()
    {
        var name = DocumentExportPolicy.SuggestFileName(
            @"C:\docs\论文 最终版.pdf",
            DocumentExportFormat.Pdf,
            DocumentExportContent.TranslationOnly);

        Assert.Equal("论文 最终版.zh.pdf", name);
        Assert.DoesNotContain('\\', name);
        Assert.DoesNotContain('/', name);
    }

    [Fact]
    public void FileDialogFilter_PutsPdfFirst()
    {
        Assert.StartsWith("PDF", DocumentExportPolicy.FileDialogFilter, StringComparison.Ordinal);
        Assert.Contains("*.pdf", DocumentExportPolicy.FileDialogFilter, StringComparison.Ordinal);
        Assert.Contains("*.md", DocumentExportPolicy.FileDialogFilter, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportResult_Factories_AreConsistent()
    {
        var ok = DocumentExportResult.Ok(@"C:\out\paper.zh.pdf");
        var failed = DocumentExportResult.Failed("磁盘空间不足");

        Assert.True(ok.Succeeded);
        Assert.Equal(@"C:\out\paper.zh.pdf", ok.TargetPath);
        Assert.Equal(string.Empty, ok.Message);
        Assert.False(failed.Succeeded);
        Assert.Equal(string.Empty, failed.TargetPath);
        Assert.Equal("磁盘空间不足", failed.Message);
    }

    [Fact]
    public void ExportRequest_DefaultFontScale_IsOne()
    {
        var layout = new DocumentLayout();
        var request = new DocumentExportRequest(
            layout,
            DocumentExportFormat.Pdf,
            DocumentExportContent.Bilingual,
            @"C:\out\paper.bilingual.pdf");

        Assert.Equal(1.0, request.FontScale);
        Assert.Same(layout, request.Layout);
    }

    // ── 双语排布：默认左右并排，新增交替页不能破坏 1.8.0 的构造调用 ─────────

    [Fact]
    public void ExportRequest_DefaultDualLayout_KeepsSideBySideWhilePolicyDefaultsToAlternating()
    {
        var request = new DocumentExportRequest(
            new DocumentLayout(),
            DocumentExportFormat.Pdf,
            DocumentExportContent.Bilingual,
            @"C:\out\paper.bilingual.pdf");

        Assert.Equal(DocumentDualLayout.SideBySide, request.DualLayout);
        Assert.Equal(DocumentDualLayout.SideBySide, DocumentDualLayoutPolicy.Default);
    }

    [Fact]
    public void ExportRequest_PositionalFontScale_KeepsDefaultDualLayout()
    {
        var request = new DocumentExportRequest(
            new DocumentLayout(),
            DocumentExportFormat.Pdf,
            DocumentExportContent.Bilingual,
            @"C:\out\paper.bilingual.pdf",
            1.2);

        Assert.Equal(1.2, request.FontScale);
        Assert.Equal(DocumentDualLayout.SideBySide, request.DualLayout);
    }

    [Fact]
    public void ExportRequest_CanSelectAlternatingPages()
    {
        var request = new DocumentExportRequest(
            new DocumentLayout(),
            DocumentExportFormat.Pdf,
            DocumentExportContent.Bilingual,
            @"C:\out\paper.bilingual.pdf",
            DualLayout: DocumentDualLayout.AlternatingPages);

        Assert.Equal(DocumentDualLayout.AlternatingPages, request.DualLayout);
        Assert.Equal(1.0, request.FontScale);
    }

    [Theory]
    [InlineData(DocumentDualLayout.SideBySide, "左右并排")]
    [InlineData(DocumentDualLayout.AlternatingPages, "原译交替页")]
    public void DualLayout_Describe_UsesChineseLabels(
        DocumentDualLayout layout,
        string expected) =>
        Assert.Equal(expected, DocumentDualLayoutPolicy.Describe(layout));

    [Fact]
    public void DualLayout_Options_PutDefaultFirstAndCoverBothLayouts()
    {
        Assert.Equal(
            [DocumentDualLayout.SideBySide, DocumentDualLayout.AlternatingPages],
            DocumentDualLayoutPolicy.Options);
        Assert.Equal(DocumentDualLayoutPolicy.Default, DocumentDualLayoutPolicy.Options[0]);
    }

    [Theory]
    [InlineData("SideBySide", DocumentDualLayout.SideBySide)]
    [InlineData("sidebyside", DocumentDualLayout.SideBySide)]
    [InlineData("AlternatingPages", DocumentDualLayout.AlternatingPages)]
    [InlineData("alternatingpages", DocumentDualLayout.AlternatingPages)]
    [InlineData(" 原译交替页 ", DocumentDualLayout.AlternatingPages)]
    [InlineData("左右并排", DocumentDualLayout.SideBySide)]
    [InlineData("1", DocumentDualLayout.AlternatingPages)]
    public void DualLayout_Parse_AcceptsEnumNamesAndChineseLabels(
        string value,
        DocumentDualLayout expected) =>
        Assert.Equal(expected, DocumentDualLayoutPolicy.Parse(value));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    [InlineData("dual")]
    [InlineData("左右交替")]
    [InlineData("99")]
    public void DualLayout_Parse_UnknownValueFallsBackToDefault(string? value) =>
        Assert.Equal(DocumentDualLayoutPolicy.Default, DocumentDualLayoutPolicy.Parse(value));
}
