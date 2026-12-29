using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Reading;

public sealed class ResearchEvidenceTests
{
    private static DocumentBlock Block(string original, string? translation = null) =>
        new() { Id = "p1-b1", PageNumber = 1, Kind = DocumentBlockKind.Body,
            Text = original, Translation = translation, Rect = ScreenRect.Empty };

    [Fact]
    public void ConcordanceDistinguishesExactRelatedAndUntranslated()
    {
        var matches = TermConcordance.Find([
            Block("Confidence interval estimation", "置信区间估计"),
            Block("confidence intervals", "另一种译法"),
            Block("confidence\u2011interval", "区间"),
            Block("CONFIDENCE INTERVAL", "区间"),
            Block("confidence interval"),
            Block("notconfidence intervals"), Block("confidence interval_A"),
        ],"confidence interval","置信区间");
        Assert.Equal(5,matches.Length);
        Assert.Equal([true,false,false,true,true],matches.Select(m => m.Exact));
        Assert.Equal(3, Assert.Single(matches.Where(m => m.Different)).Index);
        Assert.Equal("confidence intervals",matches[1].Form);
        Assert.Empty(GlossaryEntry.PromptFor("confidence intervals",[new("confidence interval","置信区间")]));
    }

    [Theory]
    [InlineData("AUC", "AUCTION AUC1 AUC_", false)]
    [InlineData("CI", "CIs", false)]
    [InlineData("α", "变量 α 表示系数", true)]
    [InlineData("p53", "mp53", false)]
    [InlineData("C++", "C++ API", true)]
    [InlineData("classifiers", "a classifier.", true)]
    [InlineData("analysis", "analysis-based study", true)]
    [InlineData("study", "two studies", true)]
    [InlineData("treatment", "retreatment", false)]
    [InlineData("model", "models", true)]
    [InlineData("interval", "intervals", true)]
    public void ConservativeWordForms(string query, string original, bool expected)
    {
        Assert.Equal(expected,TermConcordance.Find([Block(original)],query,"").Length > 0);
    }

    [Fact]
    public void TargetIsAWordAndMissingTranslationIsNotAMismatch()
    {
        var matches = TermConcordance.Find([Block("曲线下面积", "AUCTION"),Block("曲线下面积","AUC=0.90"),
            Block("曲线下面积")],"曲线下面积","AUC");
        Assert.Single(matches, m => m.Different);
        Assert.Single(TranslationReview.Compare("曲线下面积", "AUCTION",[new("曲线下面积", "AUC")]).TermDifferences);
        Assert.Empty(TranslationReview.Compare("曲线下面积","AUC=0.90",[new("曲线下面积", "AUC")]).TermDifferences);
    }

    [Fact]
    public void ConcordanceHonorsCancellation()
    {
        Assert.Throws<OperationCanceledException>(() => TermConcordance.Find([Block("one")],"one","",new CancellationToken(true)));
    }

    [Fact]
    public void MaterialIdentityIncludesDocumentPageAndExtent()
    {
        var a = new NoteItem { Kind = NoteElement.Figure, Paper = Guid.NewGuid(), CropId = Guid.NewGuid(), OriginPage = 3,
            OriginBounds = new(0,0,100,100), OriginKind = AnnotationKind.Table, Image = [1,2], Title = "Test" };
        var b = a with { CropId = Guid.NewGuid(), OriginBounds = new(0,4,100,100) };
        Assert.Equal(SourceMatch.Same, NoteSources.Match(a, a with { Title = "改写" }));
        Assert.Equal(SourceMatch.Similar, NoteSources.Match(a,b));
        Assert.Equal(SourceMatch.Similar, NoteSources.Match(a,a with { OriginBounds = new(10,0,100,100) }));
        Assert.Equal(SourceMatch.None, NoteSources.Match(a,b with { OriginPage = 4 }));
        Assert.Equal(SourceMatch.None, NoteSources.Match(a,b with { OriginBounds = new(40,20,32,16) }));
        Assert.Equal(SourceMatch.None, NoteSources.Match(a,b with { Paper = Guid.NewGuid() }));
        Assert.Equal(SourceMatch.Similar, NoteSources.Match(NoteItem.Group([a,b]),a));
        Assert.True(NoteSources.Contains(a,["表格","Test"]));
        Assert.False(NoteSources.Contains(a,["公式"]));
    }

    [Fact]
    public void SameParagraphDifferentQuotesAreSeparateSources()
    {
        var a = new NoteItem { Kind = NoteElement.Excerpt, Paper = Guid.NewGuid(), Block = "b2", Quote = "not useful" };
        Assert.Equal(SourceMatch.Same,NoteSources.Match(a,a with { Body = "comment" }));
        Assert.Equal(SourceMatch.None,NoteSources.Match(a,a with { Quote = "useful" }));
        Assert.Equal(SourceMatch.None,NoteSources.Match(a,a with { Block = "b3" }));
        Assert.Equal(SourceMatch.None,NoteSources.Match(a with { Paper = Guid.Empty },a with { Paper = Guid.Empty }));
    }

    [Fact]
    public void TableReferencesAreOutsideEditableTextAndAreNotRepeated()
    {
        var note = new NoteItem { Kind = NoteElement.Excerpt, Paper = Guid.NewGuid(), Block = "p1-b2",
            Source = "简报", Locator = "段 2", Quote = "a\tquote", Body = "手写" };
        var first = PaperRecord.Empty("A").Attach(2,note).Attach(2,note with { Id = Guid.NewGuid() })
            .SetValue(2,"独立结论").Add(4,"待核查");
        var second = PaperRecord.Empty("B").Attach(3,note with { Paper = Guid.NewGuid(), Block = "p2-b2" },true);
        Assert.Single(first.Evidence);
        Assert.Equal("独立结论",first.Results);
        Assert.Contains("手写", second.Limits);
        var table = PaperRecord.TableFor([first,second]);
        var printed = PaperRecord.WithCitations(table);
        Assert.Equal(2,table.Citations.Count);
        Assert.DoesNotContain("〔A1〕",table.Table);
        Assert.Contains("独立结论 〔A1〕",printed);
        Assert.Contains("〔B1〕",printed);
        Assert.Contains("a\tquote",table.SearchText);
        Assert.Single(new ResearchNotebook("表",[table]).SelectRange(2,0).Items);
        Assert.Empty(first.Detach(first.Evidence.First().Key).Evidence);
        Assert.Throws<InvalidDataException>(() => PaperRecord.WithCitations(table with { Table = "缺失" }));
    }

    [Fact]
    public void SubjectMeaningsSeparateClinicalAndTechnicalTerms()
    {
        Assert.Equal("精确率",SubjectMeanings.Lookup("Precision")!.Senses[0].Meanings[0]);
        Assert.Contains(SubjectMeanings.Lookup("lead")!.Senses,s => s.Meanings[0] == "导联");
        Assert.Null(SubjectMeanings.Lookup("precision medicine"));
    }
}
