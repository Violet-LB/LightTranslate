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
}
