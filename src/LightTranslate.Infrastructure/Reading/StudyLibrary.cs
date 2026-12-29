using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Documents;
using LightTranslate.Infrastructure.Storage;

namespace LightTranslate.Infrastructure.Reading;

public sealed record Revision(Guid Stamp, int Slot, DateTimeOffset Saved, int Count)
{
    public string Description => $"{Saved.LocalDateTime:MM-dd HH:mm:ss}    {Count} 项";
}

public sealed record ReadingProgress(string CurrentId, int Index, string PinnedId, string ViewId, double Fraction,
    DocumentViewMode Mode, double Scale, ReadingAppearance Appearance, Guid? ActiveImage, bool Annotating, bool ReadOriginal)
{
    internal StudyData Apply(StudyData data) => data.Paper is not { } paper ? data : data with
    {
        Paper = paper with { CurrentBlockId = CurrentId, PinnedBlockId = PinnedId, ViewportBlockId = ViewId,
            ViewportFraction = Fraction, Mode = Mode, Scale = Scale, Appearance = Appearance },
        ActiveImage = ActiveImage, Annotating = Annotating, ReadOriginal = ReadOriginal
    };
}

public sealed record WritingPlace(Guid Item, int Number, int Offset, int Length, string Kind);

public sealed partial record LibraryItem(Guid Id, string Title, string Type, string Digest, int Total, int Position,
    int Notes, DateTimeOffset Accessed, IReadOnlyList<Revision> Versions)
{
    public override string ToString() => Title;
    public bool IsNotebook { get; init; }
    public string Topic { get; init; } = "";
    public bool Starred { get; init; }
    public bool Archived { get; init; }
    public PaperRecord? Review { get; init; }
    public ReadingProgress? Progress { get; init; }
    public WritingPlace? Writing { get; init; }
    public string Location { get; init; } = "";
    public int Percent => Total == 0 ? 0 : Math.Clamp((int)Math.Round(100d * Position / Total), 1, 100);
    public Guid Stamp => Versions.FirstOrDefault()?.Stamp ?? Guid.Empty;
    public string Updated => Accessed.LocalDateTime.ToString("MM-dd  HH:mm");
    public string Detail => IsNotebook ? $"{Notes} 个内容块" : $"{Type}    {Notes} 条笔记    {Percent}%";
    public string ShortType => Type == "Markdown" ? "MD" : Type;
    public string RowDetails => IsNotebook ? $"{Notes} 项" : (Notes > 0 ? $"{Notes} 条笔记    " : "") + $"读至 {Percent}%";
    public bool IsCopy => Title.EndsWith("（恢复副本）",StringComparison.Ordinal) || Title.EndsWith("（并行副本）",StringComparison.Ordinal);
    public string Category => Topic.Length>0 ? Topic : SmartTopic.Length>0 ? SmartTopic : "未分类";
}

public sealed record StudyData(ReadingSnapshot? Paper, ResearchNotebook? Notebook)
{
    public IReadOnlyDictionary<string, string> Drafts { get; init; } = new Dictionary<string,string>();
    public Guid? ActiveImage { get; init; }
    public bool Annotating { get; init; }
    public bool ReadOriginal { get; init; }
    public WritingPlace? Writing { get; init; }
}

public sealed record LibraryMatch(LibraryItem Item, string Snippet, string Block = "", Guid? Image = null, Guid? Element = null)
{
    public bool HasSnippet => Snippet.Length > 0;
}

/// <summary>
/// 每个条目有一个加密索引和若干不可见于索引之外的暂存槽。写入新槽并落盘后才切换索引。
/// 版本号用于检测两个研读窗口的并发修改。任何冲突均分叉，不覆盖另一窗口的内容。
/// </summary>
public sealed partial class StudyLibrary(string root)
{
    private static readonly byte[] Entropy = "LightTranslate.Library.1"u8.ToArray();
    private static readonly JsonSerializerOptions Options = new() { IgnoreReadOnlyProperties = true, MaxDepth = 100 };
    private const int Limit = 160 * 1024 * 1024;
    public const int HistorySize = 8;
    private readonly object _gate = new();
    private readonly string _root = Path.GetFullPath(root);

    public bool Paused => File.Exists(Path.Combine(_root, "private-mode"));
    public void SetPaused(bool pause)
    {
        var path = Path.Combine(_root, "private-mode");
        if (pause)
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(path, "pause");
        }
        else if (File.Exists(path)) File.Delete(path);
    }

    private string Index(Guid id) => Path.Combine(_root, id.ToString("N") + ".index");
    private string VersionPath(Guid id, int slot) => Path.Combine(_root, id.ToString("N"), $"{slot}.data");

    private static void Write<T>(string path, T value, CancellationToken token)
    {
        using var stream = new MemoryStream();
        using (var zip = new BrotliStream(stream, CompressionLevel.Fastest, true))
            JsonSerializer.Serialize(zip, value, Options);
        token.ThrowIfCancellationRequested();
        var bytes = stream.ToArray();
        try
        {
            if (bytes.Length > Limit) throw new InvalidDataException("内容超过自动保存上限，请分册整理或导出。");
            var encrypted = ProtectedData.Protect(bytes, Entropy, DataProtectionScope.CurrentUser);
            Task.Run(() => StorageFile.WriteAllBytesAsync(path, encrypted, token), token).GetAwaiter().GetResult();
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static T Read<T>(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is < 1 or > Limit + 65536)
            throw new InvalidDataException("本机存档缺失或超出上限。");
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Entropy, DataProtectionScope.CurrentUser);
        try
        {
            using var zip = new BrotliStream(new MemoryStream(bytes), CompressionMode.Decompress);
            return JsonSerializer.Deserialize<T>(zip, Options) ?? throw new InvalidDataException("本机存档无法读取。");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private LibraryItem ReadIndex(Guid id)
    {
        var found = Read<LibraryItem>(Index(id));
        if (found.Id != id || found.Versions.Count == 0 || found.Versions.Any(v => v.Slot is < 0 or > HistorySize))
            throw new InvalidDataException("索引与文献版本不匹配。");
        return found;
    }

    public int Skipped { get; private set; }
    public IReadOnlyList<LibraryItem> List()
    {
        lock (_gate)
        {
            Skipped = 0;
            if (!Directory.Exists(_root)) return [];
            var items = new List<LibraryItem>();
            foreach (var name in Directory.EnumerateFiles(_root, "*.index"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out var id)) continue;
                try { items.Add(ReadIndex(id)); }
                catch (Exception ex) when (StorageError(ex)) { Skipped++; }
            }
            return items.OrderByDescending(x => x.Accessed).ToArray();
        }
    }

    public static bool StorageError(Exception e) =>
        e is IOException or CryptographicException or InvalidDataException or JsonException or UnauthorizedAccessException;

    public StudyData Load(Guid id, Guid? version = null)
    {
        lock (_gate)
        {
            var item = ReadIndex(id);
            var revision = item.Versions.FirstOrDefault(v => version is null || v.Stamp == version)
                ?? throw new InvalidDataException("此版本已变化，请刷新文献库。");
            var data = Read<StudyData>(VersionPath(id, revision.Slot));
            if (data.Paper is { } doc && !item.IsNotebook && !data.Drafts.Keys.Except(doc.Layout.Blocks.Select(b => b.Id)).Any() &&
                ReadingFile.IsValid(doc)) return version is null && item.Progress is { } view ? view.Apply(data) : data;
            if (data.Notebook is { } pad && item.IsNotebook && pad.Items.DistinctBy(x => x.Id).Count() == pad.Items.Count) return data;
            throw new InvalidDataException("存档内容不完整，请尝试较早版本。");
        }
    }

    public LibraryItem Update(Guid id, Func<LibraryItem, LibraryItem> transform)
    {
        lock (_gate)
        {
            var item = ReadIndex(id);
            var result = transform(item) with { Id = id, Versions = item.Versions };
            Write(Index(id), result, default);
            return result;
        }
    }

    public LibraryItem Save(StudyData data, LibraryItem? previous, bool checkpoint, CancellationToken token = default,
        string initialTopic = "")
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            var now = DateTimeOffset.UtcNow;
            var book = data.Paper;
            var pad = data.Notebook;
            if ((book is null) == (pad is null) || book is not null && !ReadingFile.IsValid(book))
                throw new InvalidDataException("文稿未能保存，请检查内容。");
            var entry = previous is null ? null : ReadIndex(previous.Id);
            var conflict = previous is not null && previous.Stamp != entry?.Stamp;
            if (conflict) entry = null;
            var id = entry?.Id ?? Guid.NewGuid();
            var count = book is null ? pad!.Items.Count : book.Notes.Count + book.Annotations.Count;
            var title = book?.Layout.Title ?? pad!.Title.Trim();
            if (string.IsNullOrWhiteSpace(title)) title = book is null ? "未命名笔记" : "未命名文献";
            if (conflict) title += "（并行副本）";
            var kind = book is null ? "笔记" : book.Layout.Kind == Core.Documents.DocumentKind.Pdf ? "PDF" :
                book.Layout.SourcePath.Length > 0 ? "Markdown" : "片段";
            var ordered = book is null ? null : ReadingGuide.VisibleBlocks(book.Layout);
            var total = ordered?.Count ?? pad!.Items.Count;
            var position = book is null ? count : book.CurrentBlockId.Length == 0 ? 1 :
                1 + ordered!.TakeWhile(b => b.Id != book.CurrentBlockId).Count();
            var older = entry?.Versions ?? [];
            var slot = Enumerable.Range(0, HistorySize + 1).First(n => older.All(v => v.Slot != n));
            var keep = checkpoint || older.Count < 2 || now - older[1].Saved > TimeSpan.FromMinutes(4)
                ? older : older.Skip(1);
            var head = new Revision(Guid.NewGuid(), slot, now, count);
            var range = keep.Prepend(head).Take(HistorySize).ToArray();
            var item = new LibraryItem(id, title, kind, book?.SourceDigest ?? "", total, Math.Min(total, position),
                count, now, range)
            {
                IsNotebook = pad is not null,
                Writing = pad != null ? data.Writing : null,
                Topic = entry?.Topic ?? previous?.Topic ?? initialTopic,
                TopicPinned = entry?.TopicPinned ?? previous?.TopicPinned ?? false,
                Features = book==null ? null : entry?.Features ?? SmartTopics.Extract(title,book.Layout),
                Review = entry?.Review ?? previous?.Review,
                Starred = entry?.Starred == true,
                Archived = entry?.Archived == true,
                Location = book?.Layout.SourcePath ?? ""
            };
            Write(VersionPath(id, slot), data, token);
            Write(Index(id), item, token);
            return item;
        }
    }

    public IEnumerable<LibraryMatch> Search(IEnumerable<LibraryItem> entries, string query, CancellationToken token)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool Hit(string s) => terms.All(t => s.Contains(t, StringComparison.OrdinalIgnoreCase));
        string Excerpt(string s) => ReadingGuide.Snippet(s, terms.FirstOrDefault() ?? "", 96);
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            if (terms.Length == 0) { yield return new(item, ""); continue; }
            var meta = string.Join(" ", item.Title, item.ShelfTitle,item.Type, item.Category,item.SourceGroup, string.Join(" ", item.Review?.Values ?? []));
            if (Hit(meta)) { yield return new(item, Excerpt(meta)); continue; }
            StudyData data;
            try { data = Load(item.Id); }
            catch (Exception error) when (StorageError(error)) { continue; }
            LibraryMatch? match = null;
            if (data.Paper is { } book)
            {
                foreach (var note in book.Annotations)
                {
                    var s = $"{note.KindName} {note.Label} {note.Quote} {note.MarginTranslation} {note.Comment}";
                    if (Hit(s)) { match = new(item, Excerpt(s), Image: note.Id); break; }
                }
                var notes = book.Notes.ToDictionary(n => n.BlockId);
                if (match is null)
                foreach (var block in book.Layout.Blocks)
                {
                    token.ThrowIfCancellationRequested();
                    var note = notes.GetValueOrDefault(block.Id);
                    var s = $"{block.Text} {block.Translation} {note?.Comment} {note?.Analysis}";
                    if (Hit(s)) { match = new(item, Excerpt(s), block.Id); break; }
                }
                if (match is null)
                foreach (var term in book.Glossary)
                {
                    var s = $"{term.Source} {term.Target}";
                    if (Hit(s)) { match = new(item, Excerpt(s)); break; }
                }
            }
            if (data.Notebook is { } notebook)
                foreach (var element in notebook.Items)
                {
                    var s = element.SearchText;
                    if (Hit(s)) { match = new(item, Excerpt(s), Element: element.Id); break; }
                }
            if (match is not null) yield return match;
        }
    }
}

/// <summary>同一窗口串行提交，不让前一次慢写覆盖新文字。退出时只需等待最后一次提交。</summary>
public sealed class StudySession(StudyLibrary library, LibraryItem? entry = null,string initialTopic="")
{
    private Task _previous = Task.CompletedTask;
    public LibraryItem? Entry { get; private set; } = entry;

    public Task<LibraryItem> Commit(StudyData data, bool checkpoint = false)
    {
        var prior = _previous;
        var result = Task.Run(async () =>
        {
            try { await prior.ConfigureAwait(false); }
            catch (Exception e) when (StudyLibrary.StorageError(e)) { /* 本次持有完整数据，可独立重试。 */ }
            return Entry = library.Save(data, Entry, checkpoint, initialTopic:initialTopic);
        });
        _previous = result;
        return result;
    }

    // 仅读取进度时只改加密索引，翻页不复制带图片的整份文献，也不占用编辑历史。
    public Task CommitProgress(ReadingProgress view)
    {
        var prior = _previous;
        return _previous = Task.Run(async () =>
        {
            await prior.ConfigureAwait(false);
            if (Entry is not { } previous) return;
            var result = library.Update(previous.Id, latest => latest.Stamp != previous.Stamp ? latest :
                latest with { Accessed = DateTimeOffset.UtcNow, Position = Math.Clamp(view.Index, 1, Math.Max(1,latest.Total)), Progress = view });
            if (result.Stamp == previous.Stamp) Entry = result;
        });
    }

    public void Drain() => _previous.GetAwaiter().GetResult();
}
