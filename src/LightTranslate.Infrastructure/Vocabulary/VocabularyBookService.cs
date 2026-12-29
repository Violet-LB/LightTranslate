using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Storage;

namespace LightTranslate.Infrastructure.Vocabulary;

public sealed class VocabularyBookService
{
    private const int MaximumTermLength = 200;
    private const int MaximumMeaningLength = 4000;
    private const int MaximumPartOfSpeechLength = 100;
    private const int MaximumPronunciationLength = 300;

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly VocabularyBookRepository _repository;
    private readonly TimeProvider _timeProvider;
    private VocabularyEntry[] _entries = [];

    internal VocabularyBookService(
        VocabularyBookRepository repository,
        TimeProvider? timeProvider = null)
    {
        _repository = repository;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<VocabularyEntry> Entries => _entries;

    public int Count => _entries.Length;

    /// <summary>
    /// 最近一次加载的结果。Recovered 表示原文件无法解析、已改名备份保留；
    /// Unreadable 表示原文件存在但连备份都失败，此时拒绝写入。
    /// </summary>
    public StorageLoadStatus LoadStatus { get; private set; } =
        StorageLoadStatus.Missing;

    /// <summary>读取失败时原文件的备份路径；未产生备份时为 null。</summary>
    public string? LastBackupPath { get; private set; }

    /// <summary>生词本曾无法解析，当前显示的是空词库。</summary>
    public bool RecoveredFromUnreadableFile =>
        LoadStatus == StorageLoadStatus.Recovered;

    public static VocabularyBookService CreateDefault()
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "LightTranslate");
        return new VocabularyBookService(
            new VocabularyBookRepository(
                Path.Combine(directory, "vocabulary.json")));
    }

    public async Task InitializeAsync(
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var loaded = await _repository.LoadAsync(cancellationToken);
            LoadStatus = loaded.Status;
            LastBackupPath = loaded.BackupPath;
            _entries = loaded.Entries
                .Select(NormalizeLoadedEntry)
                .OfType<VocabularyEntry>()
                .OrderByDescending(entry => entry.UpdatedAt)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool ContainsTerm(string term)
    {
        var normalizedTerm = NormalizeWhitespace(term);
        return _entries.Any(
            entry => string.Equals(
                entry.Term,
                normalizedTerm,
                StringComparison.OrdinalIgnoreCase));
    }

    public async Task<VocabularyEntry> AddOrUpdateAsync(
        VocabularyEntryDraft draft,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDraft(draft);
        VocabularyEntry saved;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var entries = _entries.ToList();
            var existingIndex = entries.FindIndex(
                entry => string.Equals(
                    entry.Term,
                    normalized.Term,
                    StringComparison.OrdinalIgnoreCase));
            if (existingIndex >= 0)
            {
                var existing = entries[existingIndex];
                saved = existing with
                {
                    Term = normalized.Term,
                    Meaning = normalized.Meaning,
                    PartOfSpeech = normalized.PartOfSpeech,
                    Pronunciation = normalized.Pronunciation,
                    UpdatedAt = now
                };
                entries[existingIndex] = saved;
            }
            else
            {
                saved = new VocabularyEntry(
                    Guid.NewGuid(),
                    normalized.Term,
                    normalized.Meaning,
                    normalized.PartOfSpeech,
                    normalized.Pronunciation,
                    now,
                    now);
                entries.Add(saved);
            }

            await SaveAndReplaceAsync(entries, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task<VocabularyEntry> UpdateAsync(
        Guid id,
        VocabularyEntryDraft draft,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDraft(draft);
        VocabularyEntry saved;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var entries = _entries.ToList();
            var existingIndex = entries.FindIndex(entry => entry.Id == id);
            if (existingIndex < 0)
            {
                throw new InvalidOperationException(
                    "这个生词条目已经不存在。");
            }

            if (entries.Any(
                    entry => entry.Id != id &&
                             string.Equals(
                                 entry.Term,
                                 normalized.Term,
                                 StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    "生词本中已经存在同名词条。");
            }

            var existing = entries[existingIndex];
            saved = existing with
            {
                Term = normalized.Term,
                Meaning = normalized.Meaning,
                PartOfSpeech = normalized.PartOfSpeech,
                Pronunciation = normalized.Pronunciation,
                UpdatedAt = _timeProvider.GetUtcNow()
            };
            entries[existingIndex] = saved;
            await SaveAndReplaceAsync(entries, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public async Task<bool> RemoveAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var removed = false;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var entries = _entries.ToList();
            removed = entries.RemoveAll(entry => entry.Id == id) > 0;
            if (removed)
            {
                await SaveAndReplaceAsync(entries, cancellationToken);
            }
        }
        finally
        {
            _gate.Release();
        }

        if (removed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return removed;
    }

    private async Task SaveAndReplaceAsync(
        List<VocabularyEntry> entries,
        CancellationToken cancellationToken)
    {
        var ordered = entries
            .OrderByDescending(entry => entry.UpdatedAt)
            .ToArray();
        await _repository.SaveAsync(ordered, cancellationToken);
        _entries = ordered;

        // The file on disk now matches this session, so a recovery notice
        // describing the previous state would be stale on every reopen.
        LoadStatus = _repository.LoadStatus;
    }

    private static VocabularyEntryDraft NormalizeDraft(
        VocabularyEntryDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var term = NormalizeWhitespace(draft.Term);
        var meaning = draft.Meaning?.Trim() ?? string.Empty;
        var partOfSpeech = draft.PartOfSpeech?.Trim() ?? string.Empty;
        var pronunciation = draft.Pronunciation?.Trim() ?? string.Empty;

        ValidateRequired(term, "词或短语", MaximumTermLength);
        ValidateRequired(meaning, "中文释义", MaximumMeaningLength);
        ValidateLength(
            partOfSpeech,
            "词性",
            MaximumPartOfSpeechLength);
        ValidateLength(
            pronunciation,
            "读音",
            MaximumPronunciationLength);

        return new VocabularyEntryDraft(
            term,
            meaning,
            string.IsNullOrWhiteSpace(partOfSpeech)
                ? "未分类"
                : partOfSpeech,
            pronunciation);
    }

    // Loading must not double as a cleanup pass: only entries that cannot be
    // used at all (null, or no term to key on) are dropped. A missing Id is
    // repaired instead of deleting an entry the user typed in; a missing
    // meaning is kept so the user can still fill it in. Stored strings are
    // coerced to non-null because JSON null reaches the search and editor
    // paths that dereference them.
    private static VocabularyEntry? NormalizeLoadedEntry(
        VocabularyEntry? entry)
    {
        if (entry is null || string.IsNullOrWhiteSpace(entry.Term))
        {
            return null;
        }

        return entry with
        {
            Id = entry.Id == Guid.Empty ? Guid.NewGuid() : entry.Id,
            Meaning = entry.Meaning ?? string.Empty,
            PartOfSpeech = entry.PartOfSpeech ?? string.Empty,
            Pronunciation = entry.Pronunciation ?? string.Empty
        };
    }

    private static string NormalizeWhitespace(string? value) =>
        string.Join(
            " ",
            (value ?? string.Empty).Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));

    private static void ValidateRequired(
        string value,
        string fieldName,
        int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{fieldName}不能为空。");
        }

        ValidateLength(value, fieldName, maximumLength);
    }

    private static void ValidateLength(
        string value,
        string fieldName,
        int maximumLength)
    {
        if (value.Length > maximumLength)
        {
            throw new ArgumentException(
                $"{fieldName}不能超过 {maximumLength} 个字符。");
        }
    }
}
