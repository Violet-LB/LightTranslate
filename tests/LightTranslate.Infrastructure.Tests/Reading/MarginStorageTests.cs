using System.IO;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using SkiaSharp;

namespace LightTranslate.Infrastructure.Tests.Reading;

public sealed class MarginStorageTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"paper-notes-{Guid.NewGuid():N}")).FullName;

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static ReadingSnapshot Notes()
    {
        var paper = ReadingSnapshot.FromText("Numbers are examples.", "图文笔记", "数字只作示例。");
        using var image = new SKBitmap(120, 85);
        image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var picture = new MarginPicture(Guid.NewGuid(), png.ToArray(), "这是图注");
        return paper with
        {
            Notes = [new ReadingNote(paper.Layout.Blocks[0].Id, "证据", "原有评论")
            {
                Markup = new MarginMarkup { Color = MarginColor.Teal, Symbol = MarginSymbol.Star, Pictures = [picture] }
            }]
        };
    }

    [Fact]
    public async Task NewDataGetsAVersionGateAndUnmarkedFilesStayCompatible()
    {
        var rich = Notes();
        var plain = rich with { Notes = [rich.Notes.Single() with { Markup = null }] };
        var path = Path.Combine(_root, "local.qyread");
        await ReadingFile.SaveAsync(path, plain, default);
        Assert.Equal(1, (await ReadingFile.LoadAsync(path, default)).Version);
        await ReadingFile.SaveAsync(path, rich, default);
        var reopened = await ReadingFile.LoadAsync(path, default);
        Assert.Equal(2, reopened.Version);
        Assert.Equal(1, rich.Version);
        var picture = reopened.Notes.Single().Markup!.Pictures.Single();
        Assert.Equal("这是图注", picture.Caption);
        Assert.Equal(rich.Notes.Single().Markup!.Pictures.Single().Preview, picture.Preview);
        Assert.False(ReadingFile.IsValid(reopened with { Version = 3 }));
        Assert.False(ReadingFile.IsValid(reopened with { Version = 0 }));
        await ReadingFile.SaveAsync(path, reopened with { Notes = plain.Notes }, default);
        Assert.Equal(1, (await ReadingFile.LoadAsync(path, default)).Version);
    }

    [Fact]
    public async Task PictureExportKeepsExistingNonPngAndCancelledTargetsIntact()
    {
        var picture = Notes().Notes.Single().Markup!.Pictures.Single();
        var path = Path.Combine(_root, "paper.qyread");
        var png = Path.Combine(_root, "image.png");
        byte[] before = [4, 8, 42];
        await File.WriteAllBytesAsync(path, before);
        await File.WriteAllBytesAsync(png, before);
        await Assert.ThrowsAsync<InvalidDataException>(() => MarginImageReader.SavePreviewAsync(path, picture, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            MarginImageReader.SavePreviewAsync(png, picture, new CancellationToken(true)));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(before, await File.ReadAllBytesAsync(png));
        Assert.Equal(2, Directory.GetFiles(_root).Length);
    }

    [Fact]
    public async Task InvalidOrCancelledChangesCannotReplaceLastGoodFile()
    {
        var study = Notes();
        var path = Path.Combine(_root, "valid.qyread");
        await ReadingFile.SaveAsync(path, study, default);
        var before = await File.ReadAllBytesAsync(path);
        var malformed = study with
        {
            Notes = [study.Notes.Single() with
            {
                Markup = new MarginMarkup { Pictures = [new(Guid.NewGuid(), [1, 2, 3])] }
            }]
        };
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadingFile.SaveAsync(path, malformed, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReadingFile.SaveAsync(path, study, new CancellationToken(true)));
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        var loaded = await ReadingFile.LoadAsync(path, default);
        Assert.Equal(MarginSymbol.Star, loaded.Notes.Single().Markup!.Symbol);
    }

    [Fact]
    public void LibrarySupportsAdjacentPlainAndIllustratedRevisions()
    {
        var library = new StudyLibrary(_root);
        var rich = Notes();
        var first = library.Save(new(rich with { Notes = [] }, null), null, true);
        var next = library.Save(new(rich, null), first, true);
        var latest = library.Load(next.Id).Paper!;
        var prior = library.Load(next.Id, first.Stamp).Paper!;
        Assert.Equal(1, prior.Version);
        Assert.Empty(prior.Notes);
        Assert.Equal(2, latest.Version);
        Assert.Equal("这是图注", latest.Notes.Single().Markup!.Pictures.Single().Caption);
        var notebook = new ResearchNotebook("研究笔记", NotebookMaterial.Collect(latest, next.Id));
        var saved = library.Save(new(null, notebook), null, true);
        Assert.Equal(MarginColor.Teal, library.Load(saved.Id).Notebook!.Items.Single().Markup?.Color);
    }

    [Fact]
    public void LocalSearchFindsCaptionsAndMarksAcrossParagraphsAndRegions()
    {
        var library = new StudyLibrary(_root);
        var paper = Notes();
        var area = new PageAnnotation(Guid.NewGuid(), 1, new(0, 0, 30, 40), AnnotationKind.Area,
            "选文", "Numbers", "", paper.Notes[0].Markup!.Pictures[0].Preview)
        {
            IsMargin = true,
            Markup = new() { Color = MarginColor.Coral, Symbol = MarginSymbol.Question }
        };
        var entry = library.Save(new(paper with { Annotations = [area] }, null), null, true);
        var index = library.List();
        var found = Assert.Single(library.Search(index, "青绿 这是图注", default));
        Assert.Equal(entry.Id, found.Item.Id);
        Assert.Equal(paper.Notes[0].BlockId, found.Block);
        Assert.Equal(area.Id, Assert.Single(library.Search(index, "疑问 珊瑚", default)).Image);
    }

    [Fact]
    public void NestedIllustrationsRoundTripAndInvalidChangesAreRejectedBeforeOverwriting()
    {
        var library = new StudyLibrary(_root);
        var markup = Notes().Notes[0].Markup!;
        var panel = new NoteItem { Image = markup.Pictures[0].Preview, Markup = markup };
        var group = NoteItem.Group([panel, new NoteItem { Image = panel.Image }]);
        var table = new NoteItem { Table = "方法\t结果\n分类\t8", Citations = [new("A1", 1, 1, panel)] };
        var old = library.Save(new(null, ResearchNotebook.New("旧版")), null, true);
        var next = library.Save(new(null, new ResearchNotebook("图组", [group, table])), old, true);
        var items = new StudyLibrary(_root).Load(next.Id).Notebook!.Items;
        Assert.Equal(markup.Pictures[0].Preview, items[0].Panels[0].Markup?.Pictures.Single().Preview);
        Assert.Equal("这是图注", items[1].Citations[0].Material.Markup?.Pictures.Single().Caption);
        Assert.Empty(library.Load(next.Id, old.Stamp).Notebook!.Items);
        var broken = panel with { Markup = new MarginMarkup { Pictures = [new(Guid.NewGuid(), [1])] } };
        foreach (var item in new[] { group with { Panels = [broken] }, table with { Citations = [new("A1", 1, 1, broken)] } })
            Assert.Throws<InvalidDataException>(() => library.Save(new(null, new ResearchNotebook("损坏", [item])), next, true));
        Assert.Equal(next.Stamp, Assert.Single(library.List()).Stamp);
    }

    [Fact]
    public void MatrixKeepsIllustratedEvidenceOutsideTheLightweightIndex()
    {
        var library = new StudyLibrary(_root);
        var doc = Notes();
        var entry = library.Save(new(doc, null), null, true);
        var passage = NotebookMaterial.Collect(doc, entry.Id).Single();
        var annotated = passage with
        {
            Kind = NoteElement.Figure,
            Block = "",
            CropId = Guid.NewGuid(),
            Image = passage.Markup!.Pictures[0].Preview
        };
        var draft = PaperRecord.Empty("对比").Attach(1, passage).Attach(2, annotated);
        var current = library.SaveReview(entry.Id, draft);
        Assert.Equal(2, current.Evidence.Count);
        var reopened = new StudyLibrary(_root);
        var light = Assert.Single(reopened.List()).Review!;
        Assert.All(light.Evidence, p =>
        {
            Assert.True(p.WithMarkup);
            Assert.Null(p.Material.Markup);
            Assert.Null(p.Material.Image);
        });
        var edited = reopened.SaveReview(entry.Id, light.SetValue(1, "更新结论"));
        var full = reopened.ResolveReview(entry.Id, edited);
        var table = PaperRecord.TableFor([full]);
        Assert.Null(table.Citations[0].Material.Image);
        Assert.Equal(annotated.Image, table.Citations[1].Material.Image);
        Assert.All(table.Citations, p => Assert.Equal("这是图注", p.Material.Markup!.Pictures[0].Caption));
        var after = reopened.SaveReview(entry.Id, full.Detach(full.Evidence[0].Key));
        Assert.Equal(annotated.CropId, Assert.Single(reopened.ResolveReview(entry.Id, after).Evidence).Material.CropId);
        var undo = reopened.SaveReview(entry.Id, after with { Evidence = full.Evidence });
        Assert.Equal(2, undo.Evidence.Count);
        var restored = reopened.ResolveReview(entry.Id, Assert.Single(reopened.List()).Review!);
        Assert.Equal(passage.Markup.Pictures[0].Id, restored.Evidence[0].Material.Markup!.Pictures.Single().Id);
        File.WriteAllBytes(Path.Combine(_root, entry.Id.ToString("N"), "figure-notes.data"), []);
        Assert.Throws<InvalidDataException>(() => reopened.ResolveReview(entry.Id, Assert.Single(reopened.List()).Review!));
        Assert.Equal(doc.Notes[0].Comment, reopened.Load(entry.Id).Paper!.Notes.Single().Comment);
    }

    [Fact]
    public async Task MarkdownWithParagraphPicturesButNoPageAnnotationsGetsANewResourceFolderPerSave()
    {
        var study = Notes();
        var path = Path.Combine(_root, "带 空格.md");
        await NotebookExport.WriteAsync(path, study, default);
        var first = await File.ReadAllTextAsync(path);
        var picture = study.Notes.Single().Markup!.Pictures.Single();
        var png = Path.Combine(_root, "带 空格.assets", $"note-{picture.Id:N}.png");
        Assert.Equal(picture.Preview, await File.ReadAllBytesAsync(png));
        Assert.Contains("这是图注", first);
        Assert.DoesNotContain(_root, first);
        await NotebookExport.WriteAsync(path, study, default);
        Assert.Equal(2, Directory.GetDirectories(_root).Length);
        Assert.Equal(picture.Preview, await File.ReadAllBytesAsync(png));
        Assert.NotEqual(first, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ResearchMarkdownKeepsLocalImagesWithoutActivatingTextInCaptions()
    {
        var doc = Notes();
        var note = NotebookMaterial.Collect(doc, Guid.NewGuid()).Single();
        var picture = note.Markup!.Pictures.Single() with { Caption = "![外部](https://example.invalid/image.png) <img>" };
        var notebook = new ResearchNotebook("图文", [note with
        {
            Body = @"$p<0.05$。", Markup = note.Markup with { Pictures = [picture] }
        }]);
        var name = Path.Combine(_root, "文档.md");
        await NotebookExport.WriteResearchAsync(name, notebook, false, default);
        var text = await File.ReadAllTextAsync(name);
        Assert.Contains("![笔记配图](", text);
        Assert.Contains("$p<0.05$", text);
        Assert.DoesNotContain("![外部](", text);
        Assert.DoesNotContain("<img>", text);
        Assert.Single(Directory.EnumerateFiles(_root, "*.png", SearchOption.AllDirectories));
    }
}
