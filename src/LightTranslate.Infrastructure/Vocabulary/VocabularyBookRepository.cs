using System.Text.Json;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Storage;

namespace LightTranslate.Infrastructure.Vocabulary;

internal sealed record VocabularyBookLoadResult(
    IReadOnlyList<VocabularyEntry> Entries,
    StorageLoadStatus Status,
    string? BackupPath);

internal sealed class VocabularyBookRepository
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _path;

    internal VocabularyBookRepository(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    internal StorageLoadStatus LoadStatus { get; private set; } =
        StorageLoadStatus.Missing;

    internal async Task<VocabularyBookLoadResult> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            LoadStatus = StorageLoadStatus.Missing;
            return new VocabularyBookLoadResult(
                [],
                StorageLoadStatus.Missing,
                null);
        }

        string json;
        try
        {
            json = await File.ReadAllTextAsync(
                _path,
                cancellationToken);
        }
        catch (IOException)
        {
            // The file may be perfectly good and merely locked right now, so
            // refuse to write instead of moving it aside.
            return RefuseWrites();
        }
        catch (UnauthorizedAccessException)
        {
            return RefuseWrites();
        }

        try
        {
            var document = JsonSerializer.Deserialize<VocabularyBookDocument>(
                json,
                SerializerOptions);
            LoadStatus = StorageLoadStatus.Loaded;
            return new VocabularyBookLoadResult(
                document?.Entries ?? [],
                StorageLoadStatus.Loaded,
                null);
        }
        catch (JsonException)
        {
            return PreserveUnreadableBook();
        }
    }

    internal async Task SaveAsync(
        IReadOnlyList<VocabularyEntry> entries,
        CancellationToken cancellationToken = default)
    {
        // Refuse while the previous load could not read the file: the content
        // may still be intact and writing would replace it with what this
        // session happens to hold.
        if (LoadStatus == StorageLoadStatus.Unreadable)
        {
            throw new StorageWriteRefusedException(
                "生词本文件当前无法读取，本次改动没有保存，以免覆盖原有数据。");
        }

        var document = new VocabularyBookDocument
        {
            Entries = entries.ToList()
        };
        var json = JsonSerializer.Serialize(
            document,
            SerializerOptions);
        await StorageFile.WriteAllTextAsync(
            _path,
            json,
            cancellationToken);

        // The file on disk now matches what this session holds, so a recovery
        // notice describing the previous state would be stale.
        LoadStatus = StorageLoadStatus.Loaded;
    }

    private VocabularyBookLoadResult RefuseWrites()
    {
        LoadStatus = StorageLoadStatus.Unreadable;
        return new VocabularyBookLoadResult(
            [],
            StorageLoadStatus.Unreadable,
            null);
    }

    private VocabularyBookLoadResult PreserveUnreadableBook()
    {
        var preserved = StorageFile.TryPreserveUnreadable(
            _path,
            out var backupPath);
        LoadStatus = preserved
            ? StorageLoadStatus.Recovered
            : StorageLoadStatus.Unreadable;
        return new VocabularyBookLoadResult(
            [],
            LoadStatus,
            backupPath);
    }

    private sealed record VocabularyBookDocument
    {
        public int Version { get; init; } = 1;

        public List<VocabularyEntry> Entries { get; init; } = [];
    }
}
