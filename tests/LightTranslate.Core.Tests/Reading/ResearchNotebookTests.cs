using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Reading;

public sealed class ResearchNotebookTests
{
    [Fact]
    public void CaptionLinksAreGroundedInActualPaperNumbers()
    {
        var blocks = ReadingGuide.VisibleBlocks(ReadingSnapshot.Example().Layout);
        var caption = blocks.Single(b => b.Kind == DocumentBlockKind.TableCaption);
        var item = new PageAnnotation(Guid.NewGuid(), caption.PageNumber, new ScreenRect(3, 4, 20, 15),
            AnnotationKind.Table, "表 1", caption.Text, "", [9,8,7]);
        var result = AnnotationEvidence.Find(item, blocks, new PaperLinks(blocks));
        Assert.Equal(caption.Translation, result.Translation);
        Assert.DoesNotContain("1",result.References.SelectMany(x=>x.Values));
        Assert.Contains(result.References, r => r.Original.Contains("100 samples") && r.Values.Contains("90%"));
        var other = blocks.Append(caption with { Id = "duplicate-table" }).ToArray();
        var ambiguous = AnnotationEvidence.Find(item, other, new PaperLinks(other));
        Assert.Empty(ambiguous.Translation);
        Assert.Empty(ambiguous.References);
    }

    [Fact]
    public void ProjectSnapshotKeepsTheOriginalSourceAndSeparateComment()
    {
        var book = ReadingSnapshot.Example();
        var paragraph = book.Layout.Blocks[2];
        var id = Guid.NewGuid();
        var material = NotebookMaterial.FromText(book, id, paragraph, 2, selection: "100 samples");
        Assert.Equal("100 samples", material.Quote);
        Assert.Contains("所在段",material.Translation);
        Assert.Equal(id,material.Paper);
        Assert.Equal(paragraph.Id,material.Block);
        Assert.Equal("第 3 段", material.Locator);
    }

    [Fact]
    public void GroupsKeepAllCropsAndSourcesAfterEdits()
    {
        var a = new NoteItem { Kind = NoteElement.Figure, Paper = Guid.NewGuid(), Image = [1], Title = "A", Body = "甲" };
        var b = new NoteItem { Kind = NoteElement.Figure, Paper = Guid.NewGuid(), Image = [2], Title = "B", Body = "乙" };
        var book = new ResearchNotebook("Study", [a,b]);
        var group = Assert.Single(book.Merge(1).Items) with { Body = "合并评论" };
        Assert.Equal(a.Image,group.Panels[0].Image);
        Assert.Contains("乙",group.SearchText);
        var split = new ResearchNotebook("Study", [group]).Split(0);
        Assert.Equal("合并评论", split.Items[0].Body);
        Assert.Equal(b.Paper,split.Items[2].Paper);
        Assert.Equal(a.Paper,split.Items[1].Paper);
    }

    [Fact]
    public void PartialExportsOnlyMarkTheChosenElements()
    {
        var first = new NoteItem { Kind = NoteElement.Section, Title = "方法" };
        var second = new NoteItem { Kind = NoteElement.Text, Body = "证据" };
        var last = new NoteItem { Kind = NoteElement.Section, Title = "结论" };
        var book = new ResearchNotebook("report", [first,second,last]);
        var section = book.SelectRange(1,1);
        Assert.Equal(2,section.Items.Count);
        var after = book.MarkExported(section);
        Assert.Equal(last.Id, Assert.Single(after.SelectRange(3,0).Items).Id);
        Assert.Equal(second.Id, Assert.Single(after.SelectRange(2,1).Items).Id);
        var updated = after with { Items = [first, second with { EditStamp = Guid.NewGuid(), Body = "补充" }, last] };
        Assert.Equal(2, updated.SelectRange(3,0).Items.Count);
        Assert.Empty(updated.MarkExported(updated).SelectRange(3,0).Items);
    }

    [Theory]
    [InlineData("precision", "Use mixed precision for training.", "数值精度")]
    [InlineData("precision", "Our classifier reports precision.", "精确率")]
    [InlineData("recall", "We compared recall over all positive cases.", "召回率")]
    [InlineData("∇", "", "梯度算子")]
    [InlineData("AUROC", "", "ROC 曲线下面积")]
    public void LocalGlossDependsOnSelectedContext(string term, string selection, string meaning)
        => Assert.Equal(meaning, SelectionGloss.Lookup(term, selection)?.Meaning);

    [Fact]
    public void ExplicitDefinitionAndLockedTermsOverrideGenericGloss()
    {
        var usage = "The Confidence Indicator (CI) is used here.";
        Assert.Equal("Confidence Indicator", SelectionGloss.Extract(usage).First(g => g.Key == "CI").Meaning);
        Assert.Equal("个人定义",SelectionGloss.Extract(usage,[new("CI", "个人定义")]).First(g=>g.Key=="CI").Meaning);
        Assert.Empty(SelectionGloss.Extract("password=simulated CI ∇"));
        Assert.NotNull(QuickSelection.Prepare("∇"));
        Assert.Null(QuickSelection.Prepare("1"));
    }
}
