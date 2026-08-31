using System.Text.Json;
using LightTranslate.Core.Vocabulary;

namespace LightTranslate.Infrastructure.Vocabulary;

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

    internal async Task<IReadOnlyList<VocabularyEntry>> LoadAsync(
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        try
        {
            var json = await File.ReadAllTextAsync(
                _path,
                cancellationToken);
            var document = JsonSerializer.Deserialize<VocabularyBookDocument>(
                json,
                SerializerOptions);
            return document?.Entries ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    internal async Task SaveAsync(
        IReadOnlyList<VocabularyEntry> entries,
        CancellationToken cancellationToken = default)
    {
        var directory = Path.GetDirectoryName(_path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var document = new VocabularyBookDocument
        {
            Entries = entries.ToList()
        };
        var json = JsonSerializer.Serialize(
            document,
            SerializerOptions);
        var temporaryPath = _path + ".tmp";
        await File.WriteAllTextAsync(
            temporaryPath,
            json,
            cancellationToken);
        File.Move(temporaryPath, _path, overwrite: true);
    }

    private sealed record VocabularyBookDocument
    {
        public int Version { get; init; } = 1;

        public List<VocabularyEntry> Entries { get; init; } = [];
    }
}
