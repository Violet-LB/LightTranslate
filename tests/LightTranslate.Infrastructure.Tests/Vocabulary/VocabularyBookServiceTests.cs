using System.IO;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Vocabulary;

namespace LightTranslate.Infrastructure.Tests.Vocabulary;

public sealed class VocabularyBookServiceTests
{
    [Fact]
    public async Task AddOrUpdateAsync_PersistsAndDeduplicatesByTerm()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        var time = new ManualTimeProvider(
            new DateTimeOffset(2026, 7, 25, 0, 0, 0, TimeSpan.Zero));
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path),
            time);
        await service.InitializeAsync();

        var first = await service.AddOrUpdateAsync(
            new VocabularyEntryDraft(
                " Take   part in ",
                "参加",
                "短语",
                ""));
        time.Advance(TimeSpan.FromMinutes(5));
        var updated = await service.AddOrUpdateAsync(
            new VocabularyEntryDraft(
                "take part in",
                "参与",
                "phrase",
                "/teɪk pɑːt ɪn/"));

        Assert.Single(service.Entries);
        Assert.Equal(first.Id, updated.Id);
        Assert.Equal(first.CreatedAt, updated.CreatedAt);
        Assert.True(updated.UpdatedAt > first.UpdatedAt);
        Assert.Equal("参与", updated.Meaning);

        var reloaded = new VocabularyBookService(
            new VocabularyBookRepository(path));
        await reloaded.InitializeAsync();
        var saved = Assert.Single(reloaded.Entries);
        Assert.Equal(updated, saved);
    }

    [Fact]
    public async Task UpdateAndRemoveAsync_ChangeStoredEntries()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));
        await service.InitializeAsync();
        var entry = await service.AddOrUpdateAsync(
            new VocabularyEntryDraft("record", "记录", "n.", "/r/"));

        var updated = await service.UpdateAsync(
            entry.Id,
            new VocabularyEntryDraft(
                "record",
                "记录；唱片",
                "n. / v.",
                "/ˈrekɔːd/"));
        var removed = await service.RemoveAsync(entry.Id);

        Assert.Equal("记录；唱片", updated.Meaning);
        Assert.True(removed);
        Assert.Empty(service.Entries);

        var repository = new VocabularyBookRepository(path);
        Assert.Empty(await repository.LoadAsync());
    }

    [Fact]
    public async Task InitializeAsync_UsesEmptyBookForDamagedJson()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(path, "{broken");
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));

        await service.InitializeAsync();

        Assert.Empty(service.Entries);
    }

    [Fact]
    public async Task UpdateAsync_RejectsDuplicateRenames()
    {
        using var directory = new TemporaryDirectory();
        var service = new VocabularyBookService(
            new VocabularyBookRepository(
                Path.Combine(directory.Path, "vocabulary.json")));
        await service.InitializeAsync();
        var first = await service.AddOrUpdateAsync(
            new VocabularyEntryDraft("first", "第一", "adj.", ""));
        await service.AddOrUpdateAsync(
            new VocabularyEntryDraft("second", "第二", "adj.", ""));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UpdateAsync(
                first.Id,
                new VocabularyEntryDraft(
                    "SECOND",
                    "冲突",
                    "adj.",
                    "")));

        Assert.Contains("同名", exception.Message);
    }

    private sealed class ManualTimeProvider(DateTimeOffset current) :
        TimeProvider
    {
        private DateTimeOffset _current = current;

        public override DateTimeOffset GetUtcNow() => _current;

        internal void Advance(TimeSpan duration) =>
            _current += duration;
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        internal TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"LightTranslate.Vocabulary.Tests.{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
