using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class PaperLinksTests
{
    private static (IReadOnlyList<DocumentBlock> Rows, PaperLinks Index) Create(string text)
    {
        var rows = ReadingGuide.VisibleBlocks(ReadingSnapshot.FromText(text, "测试").Layout);
        return (rows, new PaperLinks(rows));
    }

    [Fact]
    public void Links_Sections_FigureCaptions_And_TableMentions()
    {
        var (rows, index) = Create("""
            ## 2.1 Results

            See Fig. 2a, Table 3, and Section 2.1. The reference to Figure 10 is unresolved.

            Figure 2. Change in performance.

            Table 3. Ablations.
            """);
        var references = index.From(rows[1].Id);
        Assert.Equal(3, references.Count);
        Assert.Contains(references, r => r.TargetId == rows[0].Id && r.Label == "节 2.1");
        Assert.Contains(references, r => r.TargetId == rows[2].Id && r.Label == "图 2");
        Assert.Contains(references, r => r.TargetId == rows[3].Id && r.Label == "表 3");
        Assert.Equal(rows[1].Id, Assert.Single(index.To(rows[2].Id)).TargetId);
    }

    [Fact]
    public void Links_ReferencesWithRanges_IgnoreMissingNumbers()
    {
        var (rows, index) = Create("""
            Previous work [2, 4–7, 11] shows this.

            ## References

            [2] Entry two
            [4] Entry four
            [6] Entry six
            [7] Entry seven
            """);
        Assert.Equal(6, rows.Count);
        Assert.Equal(["[2]", "[4]", "[6]", "[7]"], index.From(rows[0].Id).Select(item => item.Label));
        Assert.All(rows.Skip(2), b => Assert.False(ReadingGuide.CanTranslate(b)));
    }

    [Fact]
    public void Links_RequireUnambiguousTarget()
    {
        var (rows, index) = Create("As in Table 1.\n\nTable 1. Scores\n\nTable 1. Different scores");
        Assert.Empty(index.From(rows[0].Id));
    }

    [Fact]
    public void Definitions_RequireMatchingInitials_AndPreserveExactExpansion()
    {
        var (rows, index) = Create("""
            We measure the area under the curve (AUC) and true positive rate (TPR).

            No definition here (XYZ).

            The AUC, TPR and XYZ are reported.
            """);
        var links = index.From(rows[2].Id);
        Assert.Equal(["area under the curve", "true positive rate"], links.Select(l => l.Definition));
        Assert.All(links, l => Assert.Equal(rows[0].Id, l.TargetId));
    }

    [Fact]
    public void PairedExcerpt_RecordsOriginalSelectionAndPeer()
    {
        var book = ReadingSnapshot.Example();
        var output = ReadingNoteWriter.Write(book with
        {
            Notes = [new ReadingNote("p1-b2", "证据", "核对分母")
            {
                Excerpt = "Only 10 belong to the positive class.",
                RelatedBlockId = "p1-b10"
            }]
        });
        Assert.Contains("Only 10", output);
        Assert.DoesNotContain("Consider a toy", output);
        Assert.Contains("所在段落译文", output);
        Assert.Contains("对照证据", output);
        Assert.Contains("A second classifier", output);
        Assert.Contains("核对分母", output);
    }
}
