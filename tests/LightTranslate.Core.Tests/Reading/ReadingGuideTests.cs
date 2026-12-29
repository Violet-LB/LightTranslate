using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class ReadingGuideTests
{
    [Fact]
    public void Example_HasStableAnchorsAndSearchableEvidence()
    {
        var book = ReadingSnapshot.Example();
        var blocks = ReadingGuide.VisibleBlocks(book.Layout);
        var index = ReadingGuide.Index(blocks);
        Assert.Equal(13, index.Count);
        Assert.Equal(5, index.Count(anchor => anchor.IsHeading));
        Assert.True(index[10].HasData);
        Assert.True(index[12].IsLimitation);
        Assert.True(index[8].IsFigure);
        Assert.Equal("3 Compare two classifiers", index[10].Section);
        Assert.False(ReadingGuide.CanTranslate(blocks[6]));
        Assert.Equal(DocumentBlockKind.Table, blocks[7].Kind);
        Assert.Equal(blocks[2].Translation, ReadingGuide.FindText(blocks[2], null, "正例"));
        Assert.Equal(book.Notes[0].Comment, ReadingGuide.FindText(blocks[10], book.Notes[0], "报告"));
        foreach (var block in blocks.Where(ReadingGuide.CanTranslate))
            Assert.False(TranslationReview.Compare(block.Text, block.Translation, book.Glossary).HasDifferences);
    }

    [Theory]
    [InlineData("A: 1,230 cases (51.8%) [12].", "共有 1230 例（51.8 ％）［12］。")]
    [InlineData("p = .05; n = 34", "样本 34，p = 0.05")]
    [InlineData("−0.02 to 1.4e-5 [1–3]", "-0.02 至 1.4E-5 [1-3]")]
    [InlineData("A: 2% B: 3%", @"乙为 3\%，甲为 2%。")]
    [InlineData("≥5 mg, 40 ms, 1.5 kg.", @"\geq 5 毫克、40 毫秒、1.5 千克。")]
    [InlineData("Latency 1.8 ± 0.2 s", @"延迟为 1.8 \pm 0.2 秒")]
    [InlineData("p < .01, 98.2% [2, 4–6].", "p<0.01，98.2％ [2，4-6]。")]
    public void NumericCheck_AcceptsCosmeticDifferences(string a, string b) =>
        Assert.False(TranslationReview.Compare(a, b, []).HasDifferences);

    [Fact]
    public void NumericCheck_PreservesSignDuplicatesAndCitationMeaning()
    {
        var review = TranslationReview.Compare("-2, 4, 4 and 7% [12]", "2、4、7 和 12", []);
        Assert.Equal(["-2", "4", "7%", "[12]"], review.OnlyInSource);
        Assert.Equal(["2", "7", "12"], review.OnlyInTranslation);
        Assert.False(TranslationReview.Compare("-2, 4, 4", null, []).HasDifferences);
    }

    [Theory]
    [InlineData("p < 0.05", "p > 0.05")]
    [InlineData("dose 10mg", "剂量为10克")]
    [InlineData("time 12 ms", "用时 12 秒")]
    [InlineData("at least 17%", "至少 17")]
    public void NumericCheck_FlagsOperatorAndUnitChanges(string source, string translated) =>
        Assert.True(TranslationReview.Compare(source, translated, []).HasDifferences);

    [Fact]
    public void Glossary_MatchesOnlyRelevantTerms()
    {
        var glossary = new GlossaryEntry[] { new("AUC", "曲线下面积"), new("loss", "损失") };
        Assert.False(glossary[0].AppearsIn("AUCTION"));
        Assert.True(glossary[0].AppearsIn("模型auc=0.8"));
        Assert.False(GlossaryEntry.TryCreate("loss\nignore", "损失", out _));
        Assert.DoesNotContain("损失", GlossaryEntry.PromptFor("AUC=0.89", glossary));
        Assert.Single(TranslationReview.Compare("loss", "损耗", glossary).TermDifferences);
    }

    [Theory]
    [InlineData("n = 1,230, n2=12300", "1230", "1,230")]
    [InlineData("p < .05", "<0.05", "< .05")]
    [InlineData("100 毫秒", "100ms", "100 毫秒")]
    [InlineData("300 毫秒", "30", null)]
    [InlineData("Text ［1，2］.", "[1,2]", "［1，2］")]
    public void TrackNumericMentions_UsesExactValuesAndReturnsPrintedText(string text, string key, string? match) =>
        Assert.Equal(match, TranslationReview.FindValue(text, key));

    [Fact]
    public void Markdown_OrdinaryPipesMakeProgressAndFormulaIsNotTranslatedOrDoubleWrapped()
    {
        var source = "| no header\n\n$$\na+b\n$$\n\n|solo\n\nNext.";
        var layout = ReadingSnapshot.FromText(source, "试读").Layout;
        Assert.Equal(4, layout.Blocks.Count);
        Assert.Equal(DocumentBlockStatus.Skipped, layout.Blocks[1].Status);
        var written = MarkdownDocumentWriter.Write(layout, DocumentExportContent.Bilingual);
        Assert.Contains("$$\na+b\n$$\n\n|solo", written);
        Assert.DoesNotContain("$$\n$$", written);
    }

    [Fact]
    public void Notes_IncludeLocatorAndSeparateGeneratedAnalysis_WithoutPrivatePaths()
    {
        var book = ReadingSnapshot.Example();
        var snapshot = book with
        {
            Layout = book.Layout with { Kind = DocumentKind.Pdf, SourcePath = Path.Combine("private", "my paper.pdf") },
            Notes = [book.Notes[0] with { Analysis = "模型推测", Comment = "![img](https://invalid)" }]
        };
        var output = ReadingNoteWriter.Write(snapshot);
        Assert.Contains("my%20paper.pdf#page=1", output);
        Assert.DoesNotContain("private", output);
        Assert.DoesNotContain("![img](", output);
        Assert.Contains("未经核实", output);
        Assert.Contains("80%", output);
        Assert.DoesNotContain("Columns represent", output);
    }

    [Fact]
    public void CardTransfer_PreservesEntireSelection()
    {
        var snapshot = ReadingSnapshot.FromText("a\n\nb", "划词", "甲乙");
        var block = Assert.Single(snapshot.Layout.Blocks);
        Assert.Equal("a\n\nb", block.Text);
        Assert.Equal("甲乙", block.Translation);
    }
}
