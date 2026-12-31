using System.IO;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class PdfUpgradeTests
{
    private static DocumentBlock Block(string id,string text,ScreenRect rect) =>
        new() {Id=id,PageNumber=1,Rect=rect,Text=text,Kind=DocumentBlockKind.Body};
    private static readonly ScreenRect Page=new(0,0,612,792);
    private static readonly ScreenRect Left=new(48,121,252,102);
    private static readonly ScreenRect Right=new(312,121,252,102);
    private static readonly ScreenRect Upper=new(80,53,452,30);

    private static DocumentLayout Layout(bool previous)=>new()
    {
        SourcePath="test.pdf", Title="Teaching article", Pages=[new DocumentPageInfo(1,Page)],
        LayoutRevision=previous?0:DocumentLayout.PaperRevision,
        Blocks=previous ? [Block("p1-b0","Unchanged",Upper) with {Translation="正确",Status=DocumentBlockStatus.Done},
            Block("p1-b1","Mixed AB",Left.Union(Right)) with {Translation="混栏旧译",Status=DocumentBlockStatus.Done}] :
           [Block("p1-b0","Left text",Left),Block("p1-b1","Right text",Right),Block("p1-b2","Unchanged",Upper)]
    };
    [Fact]
    public void StableAnchorsSurviveAndMixedColumnsNeverAttachToWrongText()
    {
        var area = new PageAnnotation(Guid.NewGuid(),1,Left,AnnotationKind.Area,"图1","图注","标注",[1,2,3]);
        var input=new StudyData(new ReadingSnapshot
        {
            Layout=Layout(true), SourceDigest="fixture", CurrentBlockId="p1-b1", Notes=[new("p1-b1","要点","旧批注"),new("p1-b0","要点","独立批注")],
            Revised=["p1-b1"], Flagged=["p1-b1"], Annotations=[area], Glossary=[new("precision","精确率")]
        },null){Drafts=new Dictionary<string,string>{{"p1-b0","草稿"},{"p1-b1","旧草稿"}}};
        var next=PdfStudyUpgrade.Reconcile(input,Layout(false));
        var paper=next.Paper!;
        Assert.Equal("Unchanged",paper.Layout.FindBlock("p1-b0")!.Text);
        Assert.Equal("正确",paper.Layout.FindBlock("p1-b0")!.Translation);
        Assert.Null(paper.Layout.FindBlock("p1-b1"));
        Assert.All(paper.Layout.Blocks.Where(b=>b.Id!="p1-b0"),b=>Assert.Null(b.Translation));
        Assert.Equal("独立批注",Assert.Single(paper.Notes).Comment);
        Assert.Equal("草稿",next.Drafts["p1-b0"]);
        var stored=Assert.Single(paper.Previous);
        Assert.Equal("旧批注",stored.Note!.Comment);
        Assert.True(stored.Revised && stored.Flagged);
        Assert.Equal("混栏旧译",stored.Translation);
        Assert.Equal("旧草稿",stored.Draft);
        Assert.Same(area,Assert.Single(paper.Annotations));
        Assert.Equal("精确率",Assert.Single(paper.Glossary).Target);
        Assert.True(paper.Appearance.PdfMargins);
        Assert.False(PdfStudyUpgrade.Needed(paper));
        Assert.Same(next,PdfStudyUpgrade.Reconcile(next,Layout(false)));
    }
    [Fact]
    public void MismatchedOrTruncatedPageKeepsOldVersion()
    {
        var previous=new StudyData(new ReadingSnapshot{Layout=Layout(true),SourceDigest="fixture"},null);
        Assert.Same(previous,PdfStudyUpgrade.Reconcile(previous,Layout(false) with {Pages=[]}));
        Assert.Same(previous,PdfStudyUpgrade.Reconcile(previous,Layout(false) with {Pages=[new(1,new(0,0,595,842))]}));
        Assert.Same(previous,PdfStudyUpgrade.Reconcile(previous,Layout(false) with {Blocks=[]}));
    }

    [Fact]
    public void BoxExtractsOnlyWordsInsideAndKeepsOriginalColumnOrder()
    {
        static DocumentWord W(string text,double x,double y)=>new(text,new(x,y,34,9),new DocumentBlockStyle(10),false,false);
        var words=new[]{W("Prior",49,40),W("RightA",312,75),W("LeftA",250,75),W("RightB",312,87),W("LeftB",250,87),W("After",51,115)};
        var columns=new DocumentColumnLayout([new(0,0,300,792),new(312,0,300,792)],[new(300,0,12,792)],"fixture");
        var both=PdfLayoutExtractor.TextInRegion(1,Page,words,columns,new(224,74,124,25));
        Assert.Equal("LeftA LeftB\n\nRightA RightB",both);
        Assert.Equal("LeftA LeftB",PdfLayoutExtractor.TextInRegion(1,Page,words,columns,new(224,74,80,25)));
        Assert.Empty(PdfLayoutExtractor.TextInRegion(1,Page,words,columns,new(101,51,20,21)));
    }

    [Fact]
    public void CurrentPapersWithoutCandidateEquationsDoNotRequireReindexing()
    {
        var paper = new ReadingSnapshot { Layout = Layout(false) with { LayoutRevision = 3 }, SourceDigest = "fixture" };
        Assert.False(PdfStudyUpgrade.Needed(paper));
        Assert.False(PdfStudyUpgrade.Needed(paper with { Layout = Layout(true), SourceDigest = "" }));
        var body = Block("one", "A = f(x) (1) The two examples are distinct.", Left);
        var old = paper with { Layout = paper.Layout with { Blocks = [body] } };
        Assert.True(PdfStudyUpgrade.Needed(old));
        var unchanged = old with
        {
            CurrentBlockId = body.Id,
            PinnedBlockId = body.Id,
            Notes = [new("one", "证据", "保留该词句")],
            Appearance = new ReadingAppearance { MarginSides = MarginSides.Left, PdfMargins = false }
        };
        var kept = PdfStudyUpgrade.Reconcile(new(unchanged, null), old.Layout with { LayoutRevision = DocumentLayout.PaperRevision });
        Assert.Equal(unchanged.Appearance, kept.Paper!.Appearance);
        Assert.Equal(unchanged.CurrentBlockId, kept.Paper.CurrentBlockId);
        Assert.Equal(unchanged.Notes.Single(), kept.Paper.Notes.Single());
        Assert.False(PdfStudyUpgrade.Needed(kept.Paper));
    }

    [Fact]
    public void SplitNumberedFormulaDoesNotMoveNotesOntoUnrelatedProse()
    {
        var body = Block("one", "s = f(x) (1) The next sentence starts here.", Left) with
        {
            Translation = "旧版混合译文",
            Status = DocumentBlockStatus.Done
        };
        var stable = Block("two", "Unchanged paragraph.", Right);
        var old = new ReadingSnapshot
        {
            SourceDigest = "fixture",
            Layout = Layout(false) with { LayoutRevision = 3, Blocks = [body, stable] },
            CurrentBlockId = stable.Id,
            ViewportBlockId = stable.Id,
            ViewportFraction = .55,
            Appearance = new ReadingAppearance { PdfMargins = false, MarginSides = MarginSides.Right },
            Notes = [new ReadingNote(body.Id, "方法", "公式批注") { Markup = new() { Symbol = MarginSymbol.Question } }]
        };
        var next = Layout(false) with
        {
            Blocks = [
            Block("one", "s = f(x) (1)", Left) with { Kind = DocumentBlockKind.Formula, Status = DocumentBlockStatus.Skipped },
            Block("two", "The next sentence starts here.", Left), stable with { Id = "three" }
        ]
        };
        var updated = PdfStudyUpgrade.Reconcile(new StudyData(old, null), next).Paper!;
        Assert.Equal(old.Appearance, updated.Appearance);
        Assert.Equal(old.ViewportBlockId, updated.ViewportBlockId);
        Assert.Equal(.55, updated.ViewportFraction);
        Assert.Equal(stable.Text, updated.Layout.FindBlock(stable.Id)?.Text);
        Assert.Empty(updated.Notes);
        var archived = Assert.Single(updated.Previous);
        Assert.Equal(MarginSymbol.Question, archived.Note!.Markup!.Symbol);
        Assert.Equal("旧版混合译文", archived.Translation);
        Assert.All(updated.Layout.Blocks, b => Assert.True(string.IsNullOrWhiteSpace(b.Translation)));
    }

    [Fact]
    public async Task PreservesSideAndTranslationOnEncryptedFileRoundTrip()
    {
        var file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".qyread");
        try
        {
            var note=new PageAnnotation(Guid.NewGuid(),1,Left,AnnotationKind.Area,"圈译","excerpt","我的笔记",[1,2,3])
                {IsMargin=true,MarginTranslation="一段译文"};
            var snapshot=new ReadingSnapshot{Layout=Layout(false),Annotations=[note],
                Appearance=new ReadingAppearance{PdfMargins=true,MarginSides=MarginSides.Both,ActiveMargin=note.Id},
                LeftMargins=new Dictionary<string,bool>{{"p1-b1",true}},ExpandedMargins=["p1-b1"],
                MarginPositions=new Dictionary<string,double>{{"p1-b1",.27}}};
            await ReadingFile.SaveAsync(file,snapshot,default);
            var loaded=await ReadingFile.LoadAsync(file,default);
            Assert.Equal(.27,loaded.MarginPositions["p1-b1"]);
            Assert.True(loaded.LeftMargins["p1-b1"]);
            Assert.Equal(MarginSides.Both,loaded.Appearance.MarginSides);
            Assert.Equal(note.Id,loaded.Appearance.ActiveMargin);
            Assert.Equal("一段译文",loaded.Annotations.Single().MarginTranslation);
            Assert.Equal("我的笔记",loaded.Annotations.Single().Comment);
            Assert.Equal("p1-b1",Assert.Single(loaded.ExpandedMargins));
        }
        finally { if(File.Exists(file))File.Delete(file); }
    }
}
