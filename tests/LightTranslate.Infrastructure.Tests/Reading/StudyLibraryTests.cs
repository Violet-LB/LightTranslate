using System.IO;
using System.Text;
using System.Security.Cryptography;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class StudyLibraryTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"study-library-{Guid.NewGuid():N}");
    private readonly StudyLibrary _library;
    private static StudyData Document(string label) => new(ReadingSnapshot.FromText("# " + label + "\n\nAn explicit passage 90091.", label), null);
    public StudyLibraryTests() => _library = new StudyLibrary(_folder);

    [Fact]
    public async Task CategoryCatalogAndInitialTopicSurviveRestartWithoutChangingTheSource()
    {
        _library.CreateTopic(false,"Local-Topic-920819");
        _library.CreateTopic(false,"Local-Topic-920819");
        var again=new StudyLibrary(_folder);
        Assert.Equal("Local-Topic-920819",Assert.Single(again.TopicNames(false)));
        Assert.Empty(again.TopicNames(true));
        Assert.DoesNotContain("Local-Topic-920819",Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(_folder,"paper-topics.data"))));
        var data=Document("Xiao_2026_ACL_When_Correct_Beliefs_Collapse");
        var first=_library.Save(data,null,true);
        Assert.Equal("ACL · 2026",first.ShelfGroup);
        Assert.Equal("未分类",first.Category);
        var session=new StudySession(_library,initialTopic:"模型验证");
        var entry=await session.Commit(data);
        Assert.Equal("模型验证",entry.ShelfGroup);
        _library.Update(entry.Id,item=>item with { Topic="新方向",Starred=true });
        var edited=await session.Commit(data);
        Assert.Equal("新方向",edited.ShelfGroup);
        Assert.True(edited.Starred);
        Assert.Equal(data.Paper!.Layout.Title,again.Load(edited.Id).Paper!.Layout.Title);
    }

    [Theory]
    [InlineData("Xiao_2026_ACL_When_Correct_Beliefs_Collapse_Epistemic_Resilience_of_LLMs_under_Clinical_Pressure","医疗大模型")]
    [InlineData("Medical visual question answering with vision language models","医学视觉问答")]
    [InlineData("基于心电图识别心血管风险","心电与心血管")]
    [InlineData("Speculative decoding for large language models","推测解码")]
    [InlineData("A study of model performance","未分类")]
    public void ClassifyLocallyWithManualOverrideAndOptOut(string title,string expected)
    {
        var entry=_library.Save(Document(title),null,true);
        var classified=Assert.Single(_library.Catalog());
        Assert.Equal(expected,classified.Category);
        Assert.Empty(_library.List().Single().Topic);
        _library.Update(entry.Id,i=>i with {Topic="个人课题"});
        Assert.Equal("个人课题",Assert.Single(_library.Catalog()).Category);
        _library.Update(entry.Id,i=>i with {Topic="",TopicPinned=true});
        Assert.Equal("未分类",Assert.Single(_library.Catalog()).Category);
        _library.Update(entry.Id,i=>i with {TopicPinned=false,Features=null});
        Assert.Equal(expected,Assert.Single(new StudyLibrary(_folder).Catalog()).Category);
        Assert.Equal(entry.Stamp,_library.List().Single().Stamp);
    }

    [Fact]
    public void ManualExamplesHelpSimilarTitlesButNotUnrelatedBooks()
    {
        _library.Save(Document("Pairwise citation graph ranking via lexical distances"),null,true,initialTopic:"论文检索");
        var match=_library.Save(Document("Lexical distances for pairwise citation graph search"),null,true);
        var other=_library.Save(Document("Diet and nutrition in families"),null,true);
        var catalog=_library.Catalog();
        Assert.Equal("论文检索",catalog.Single(i=>i.Id==match.Id).Category);
        Assert.Equal("未分类",catalog.Single(i=>i.Id==other.Id).Category);
    }

    [Fact]
    public void MatrixSnapshotsAreEncryptedDetachedFromTheIndexAndPersistAcrossEdits()
    {
        var document = Document("evidence-study");
        var paper = _library.Save(document,null,true);
        var current = new NoteItem { Kind = NoteElement.Figure, Paper = paper.Id, CropId = Guid.NewGuid(),
            Image = Encoding.UTF8.GetBytes("binary-evidence-file-do-not-reveal"), Title = "sensitive-figure-label" };
        var draft = PaperRecord.Empty(paper.Title).Attach(2,current);
        var result = _library.SaveReview(paper.Id,draft);
        Assert.NotEqual(Guid.Empty,result.Revision);
        var other = new StudyLibrary(_folder);
        var index = Assert.Single(other.List());
        Assert.Null(Assert.Single(index.Review!.Evidence).Material.Image);
        var full = other.ResolveReview(index.Id,index.Review);
        Assert.Equal(current.Image,Assert.Single(full.Evidence).Material.Image);
        Assert.Throws<InvalidDataException>(() => other.SaveReview(paper.Id,draft.SetValue(2,"old window")));
        other.SaveReview(index.Id,index.Review.SetValue(2,"rewritten"));
        var newer = _library.Save(document, paper, false);
        Assert.Equal("rewritten",newer.Review!.Results);
        Assert.Equal(current.Image,other.ResolveReview(index.Id,newer.Review).Evidence.Single().Material.Image);
        foreach (var file in Directory.GetFiles(_folder,"*",SearchOption.AllDirectories))
        {
            var raw = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain("sensitive-figure-label",raw);
            Assert.DoesNotContain("binary-evidence-file-do-not-reveal",raw);
        }
        var removed = newer.Review.Detach(newer.Review.Evidence.Single().Key);
        _library.SaveReview(index.Id,removed);
        Assert.Empty(Assert.Single(_library.List()).Review!.Evidence);
    }

    [Fact]
    public void DoesNotMisattributeEvidenceOrSaveIncompleteImages()
    {
        var item = _library.Save(Document("p1"),null,true);
        var figure = new NoteItem { Paper = Guid.NewGuid(), Kind = NoteElement.Figure, Image = [10], CropId = Guid.NewGuid() };
        var review = PaperRecord.Empty("p1").Attach(0,figure);
        Assert.Throws<InvalidDataException>(() => _library.SaveReview(item.Id,review));
        var missing = review.Evidence.Single() with { Material = figure with { Paper = item.Id, Image = null }};
        Assert.Throws<InvalidDataException>(() => _library.SaveReview(item.Id,review with { Evidence = [missing] }));
        Assert.Null(Assert.Single(_library.List()).Review);
    }

    [Fact]
    public void SearchCombinesMetadataAndTermsFromSeveralPlacesButNeverSeveralDocuments()
    {
        var picture = new PageAnnotation(Guid.NewGuid(), 1, new(0, 0, 40, 20), AnnotationKind.Figure,
            "图一", "Calibration", "核查图注", [1])
        { IsMargin = true };
        var doc = ReadingSnapshot.FromText("Alpha values.\n\nOnly the validation split.", "Testing Orion") with
        {
            Annotations = [picture]
        };
        var entry = _library.Save(new(doc, null), null, true, initialTopic: "文献试读");
        _library.Save(Document("Unrelated Mango"), null, true);
        var all = _library.Catalog();
        var hit = Assert.Single(_library.Search(all, "orion　文献试读 核查图注", default));
        Assert.Equal(picture.Id, hit.Image);
        Assert.Contains("核查图注", hit.Snippet);
        var combined = Assert.Single(_library.Search(all, "alpha validation 核查图注", default));
        Assert.Equal(entry.Id, combined.Item.Id);
        Assert.Equal(picture.Id, combined.Image);
        var block = Assert.Single(_library.Search(all, "Orion validation", default));
        Assert.Equal(doc.Layout.Blocks.Last().Id, block.Block);
        Assert.Empty(_library.Search(all, "核查图注 Mango", default));
    }

    [Fact]
    public void NotebookNameAndVariousNotesCanNarrowTheResultTogether()
    {
        var first = new NoteItem { Title = "Comparison", Body = "Confidence" };
        var second = new NoteItem { Title = "Discussion", Body = "论文复核" };
        var pad = new ResearchNotebook("Lab Notebook", [first, second]);
        var entry = _library.Save(new(null, pad), null, true);
        var found = Assert.Single(_library.Search([entry], "lab　discussion 论文复核", default));
        Assert.Equal(second.Id, found.Element);
        Assert.NotEmpty(_library.Search([entry], "confidence 论文复核", default));
    }

    [Fact]
    public void SearchBuffersOnlyAnActiveSearchAndObservesEditsFromOtherWindows()
    {
        var prior = _library.Save(Document("before"), null, true);
        Assert.Single(_library.Search([prior], "90091", default));
        Assert.Equal(1, _library.BufferedDocumentCount);
        var again = new StudyLibrary(_folder);
        var after = again.Save(new(ReadingSnapshot.FromText("Adjusted text in another window.", "before"), null),
            prior, true);
        Assert.Empty(_library.Search([prior], "90091", default));
        Assert.Single(_library.Search([after], "Adjusted", default));
        _library.SetPaused(true);
        Assert.Equal(0, _library.BufferedDocumentCount);
        Assert.Single(_library.Search([after], "Adjusted", default));
        Assert.Equal(0, _library.BufferedDocumentCount);
        _library.SetPaused(false);
        Assert.Single(_library.Search([after], "Adjusted", default));
        Assert.Equal(1, _library.BufferedDocumentCount);
        Assert.Single(_library.Search([after], "", default));
        Assert.Equal(0, _library.BufferedDocumentCount);
        Assert.Throws<OperationCanceledException>(() => _library.Search([after], "abc", new(true)).ToArray());
    }

    [Fact]
    public void SearchNeverStoresPlaintextAndSurvivesRestart()
    {
        var title = "unique-material-917123";
        var item = _library.Save(Document(title), null, true);
        _library.Update(item.Id, e => e with { Starred = true, Topic = "研究主题" });
        var again = new StudyLibrary(_folder);
        var entry = Assert.Single(again.List());
        Assert.True(entry.Starred);
        Assert.Equal("研究主题", entry.Topic);
        var hit = Assert.Single(again.Search([entry], "passage 90091", default));
        Assert.NotEmpty(hit.Block);
        Assert.Contains("90091", hit.Snippet);
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain(title, file);
            var bytes = Encoding.UTF8.GetString(File.ReadAllBytes(file));
            Assert.DoesNotContain(title, bytes);
            Assert.DoesNotContain("研究主题", bytes);
            Assert.DoesNotContain("90091", bytes);
        }
    }

    [Fact]
    public void ConflictingWindowsMakeIndependentVersions()
    {
        var start = _library.Save(Document("start"), null, true);
        var first = _library.Save(Document("First window"), start, true);
        var second = _library.Save(Document("Second window"), start, true);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(2, _library.List().Count);
        Assert.Equal("First window", _library.Load(first.Id).Paper!.Layout.Title);
        Assert.Equal("Second window", _library.Load(second.Id).Paper!.Layout.Title);
        Assert.Equal("start", _library.Load(first.Id, start.Stamp).Paper!.Layout.Title);
    }

    [Fact]
    public void RingRestoresEveryRetainedVersionAndRefusesExpiredIds()
    {
        var start = _library.Save(Document("initial"), null, false);
        var entry = start;
        for (var i = 0; i < 20; i++) entry = _library.Save(Document("paper-" + i), entry, true);
        Assert.Equal(StudyLibrary.HistorySize, entry.Versions.Count);
        Assert.Equal(StudyLibrary.HistorySize, entry.Versions.Select(v => v.Slot).Distinct().Count());
        foreach (var (stamp, i) in entry.Versions.Select((stamp, i) => (stamp,i)))
            Assert.Equal($"paper-{19-i}", _library.Load(entry.Id, stamp.Stamp).Paper!.Layout.Title);
        Assert.Throws<InvalidDataException>(() => _library.Load(entry.Id, start.Stamp));
        Assert.InRange(Directory.GetFiles(_folder, "*.data", SearchOption.AllDirectories).Length, 8, 9);
    }

    [Fact]
    public async Task RapidInputCannotReplaceTheLatestDraftWithAnOlderOne()
    {
        var session = new StudySession(_library);
        var records = Enumerable.Range(0, 12).Select(i => session.Commit(Document($"Version {i}"))).ToArray();
        await Task.WhenAll(records);
        Assert.Equal("Version 11", _library.Load(session.Entry!.Id).Paper!.Layout.Title);
        Assert.Single(_library.List());
    }

    [Fact]
    public void CorruptHeadLeavesPreviousRevisionReadable()
    {
        var prior = _library.Save(Document("prior"), null, true);
        var now = _library.Save(Document("latest"), prior, true);
        var path = Path.Combine(_folder, now.Id.ToString("N"), now.Versions[0].Slot + ".data");
        File.WriteAllBytes(path, [1,2,3]);
        Assert.Throws<CryptographicException>(() => _library.Load(now.Id));
        Assert.Equal("prior", _library.Load(now.Id, prior.Stamp).Paper!.Layout.Title);
    }

    [Fact]
    public void DamagedIndexDoesNotPreventOtherItemsFromOpening()
    {
        _library.Save(Document("OK"), null, true);
        var damaged = _library.Save(Document("damaged"), null, true);
        var path = Path.Combine(_folder, damaged.Id.ToString("N") + ".index");
        File.WriteAllBytes(path,[4,5,6]);
        Assert.Equal("OK", Assert.Single(_library.List()).Title);
        Assert.Equal(1, _library.Skipped);
        Assert.Equal(3, new FileInfo(path).Length);
    }

    [Fact]
    public void CancelBeforeSaveDoesNotPublishRevision()
    {
        var prior = _library.Save(Document("initial"), null, true);
        Assert.ThrowsAny<OperationCanceledException>(() => _library.Save(Document("bad"), prior, true, new CancellationToken(true)));
        Assert.Equal(prior.Stamp, _library.List()[0].Stamp);
    }

    [Fact]
    public void PaperDraftAndIndependentProjectAreNotMixed()
    {
        var doc = Document("Source");
        var draft = doc with { Drafts = new Dictionary<string, string> { [doc.Paper!.Layout.Blocks[1].Id] = "未采纳修订" } };
        var item = _library.Save(draft, null, true);
        var stored = _library.Load(item.Id);
        Assert.Equal("未采纳修订", stored.Drafts.Values.Single());
        Assert.True(string.IsNullOrWhiteSpace(stored.Paper!.Layout.Blocks[1].Translation));
        var pad = _library.Save(new(null, ResearchNotebook.Review("研究问题")), null, true);
        Assert.True(pad.IsNotebook);
        Assert.Equal(6, _library.Load(pad.Id).Notebook!.Items.Count);
    }

    [Fact]
    public void PauseIsPersistentWithoutReadingOrWritingUserSettings()
    {
        _library.SetPaused(true);
        Assert.True(new StudyLibrary(_folder).Paused);
        _library.SetPaused(false);
        Assert.False(new StudyLibrary(_folder).Paused);
        Assert.False(File.Exists(Path.Combine(_folder, "settings.json")));
    }
    [Fact]
    public async Task MovingInAPaperDoesNotRewriteFiguresOrDiscardEdits()
    {
        var data = Document("Positions");
        var entry = _library.Save(data, null, true);
        var version = Directory.GetFiles(_folder, "*.data", SearchOption.AllDirectories).Single();
        var bytes = await File.ReadAllBytesAsync(version);
        var session = new StudySession(_library, entry);
        var block = data.Paper!.Layout.Blocks[1];
        var view = new ReadingProgress(block.Id, 2, "", block.Id, 0.25, data.Paper.Mode, 1.25,
            new ReadingAppearance { Parallel = true }, null, false, true);
        await session.CommitProgress(view);
        Assert.Single(_library.List().Single().Versions);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(version));
        var restored = _library.Load(entry.Id);
        Assert.Equal(1.25, restored.Paper!.Scale);
        Assert.True(restored.Paper.Appearance.Parallel);
        Assert.Equal(block.Id, restored.Paper.CurrentBlockId);
        Assert.Equal(0.25, restored.Paper.ViewportFraction);
        Assert.Equal(1, _library.Load(entry.Id, entry.Stamp).Paper!.Scale);
    }

    [Fact]
    public async Task StaleViewDoesNotOverwriteConcurrentContentOrItsLocation()
    {
        var start = _library.Save(Document("First"), null, true);
        var stale = new StudySession(_library,start);
        _library.Save(Document("Revised"), start, true);
        await stale.CommitProgress(new("stale", 1, "", "stale", 0, Core.Documents.DocumentViewMode.SideBySide,
            1.5, new(), null, false, false));
        Assert.Equal("Revised", _library.Load(start.Id).Paper!.Layout.Title);
        Assert.Equal(1, _library.Load(start.Id).Paper!.Scale);
        var other = await stale.Commit(Document("My own edits"));
        Assert.NotEqual(start.Id, other.Id);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder) && Path.GetFileName(_folder).StartsWith("study-library-", StringComparison.Ordinal))
            Directory.Delete(_folder, true);
    }
}
