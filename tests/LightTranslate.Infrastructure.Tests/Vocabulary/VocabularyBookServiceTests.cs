using System.IO;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Storage;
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
        var reloadedBook = await repository.LoadAsync();
        Assert.Empty(reloadedBook.Entries);
    }

    [Fact]
    public async Task InitializeAsync_PreservesUnreadableBookInsteadOfDiscardingIt()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(path, "{broken");
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));

        await service.InitializeAsync();

        Assert.Empty(service.Entries);
        Assert.Equal(StorageLoadStatus.Recovered, service.LoadStatus);
        Assert.True(service.RecoveredFromUnreadableFile);
        Assert.NotNull(service.LastBackupPath);
        Assert.Equal(
            "{broken",
            await File.ReadAllTextAsync(service.LastBackupPath!));

        // 备份成功后继续写入是安全的：原文件已保留，不会被一条新词条覆盖掉。
        await service.AddOrUpdateAsync(
            new VocabularyEntryDraft("kept", "保留", "v.", ""));
        Assert.Single(service.Entries);
    }

    [Fact]
    public async Task InitializeAsync_KeepsEntriesWithMissingIdByRepairingThem()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "entries": [
                {
                  "id": "00000000-0000-0000-0000-000000000000",
                  "term": "kept",
                  "meaning": "保留",
                  "partOfSpeech": "v.",
                  "pronunciation": "",
                  "createdAt": "2026-07-25T00:00:00+00:00",
                  "updatedAt": "2026-07-25T00:00:00+00:00"
                }
              ]
            }
            """);
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));

        await service.InitializeAsync();

        // 加载不应顺带做清理：Id 缺失可以补，用户输入的词条不能因此消失。
        var entry = Assert.Single(service.Entries);
        Assert.Equal("kept", entry.Term);
        Assert.NotEqual(Guid.Empty, entry.Id);
    }

    [Fact]
    public async Task InitializeAsync_CoercesNullStoredStrings()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(
            path,
            """
            {
              "entries": [
                {
                  "id": "6f1d0f8e-2b1a-4c3d-9e5f-7a8b9c0d1e2f",
                  "term": "kept",
                  "meaning": null,
                  "partOfSpeech": null,
                  "pronunciation": null,
                  "createdAt": "2026-07-25T00:00:00+00:00",
                  "updatedAt": "2026-07-25T00:00:00+00:00"
                }
              ]
            }
            """);
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));

        await service.InitializeAsync();

        // 保留词条而不是丢弃，同时把 null 归一成空串：生词本的搜索路径会直接
        // 解引用这些字段，null 会让搜索框一按就崩。
        var entry = Assert.Single(service.Entries);
        Assert.Equal(string.Empty, entry.Meaning);
        Assert.Equal(string.Empty, entry.PartOfSpeech);
        Assert.Equal(string.Empty, entry.Pronunciation);
    }

    [Fact]
    public async Task AddOrUpdateAsync_RefreshesLoadStatusAfterAWrite()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(path, "{broken");
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));
        await service.InitializeAsync();
        Assert.True(service.RecoveredFromUnreadableFile);

        await service.AddOrUpdateAsync(
            new VocabularyEntryDraft("kept", "保留", "v.", ""));

        // 写入成功后磁盘已与本会话一致，恢复提示不应在每次打开窗口时重复出现。
        Assert.Equal(StorageLoadStatus.Loaded, service.LoadStatus);
        Assert.False(service.RecoveredFromUnreadableFile);
    }

    [Fact]
    public async Task InitializeAsync_ToleratesNullEntriesInStoredBook()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(path, """{"entries":[null]}""");
        var service = new VocabularyBookService(
            new VocabularyBookRepository(path));

        await service.InitializeAsync();

        Assert.Empty(service.Entries);

        // 关键是被解析成功而不是被当成损坏文件：证明 null 元素确实被容错跳过。
        Assert.Equal(StorageLoadStatus.Loaded, service.LoadStatus);
    }

    [Fact]
    public async Task SaveAsync_IsRefusedWhenTheOriginalCannotBePreserved()
    {
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, "vocabulary.json");
        await File.WriteAllTextAsync(path, "{broken");
        var repository = new VocabularyBookRepository(path);

        // 独占打开让读取与改名同时失败，构造出「读了但备份不了」的真实现场。
        using (new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.ReadWrite,
                   FileShare.None))
        {
            await repository.LoadAsync();
            Assert.Equal(
                StorageLoadStatus.Unreadable,
                repository.LoadStatus);

            await Assert.ThrowsAsync<StorageWriteRefusedException>(
                () => repository.SaveAsync([]));
        }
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
