using System.IO;

namespace LightTranslate.Infrastructure.Reading;

public sealed partial class StudyLibrary
{
    // 用户连续输入时不重复解密整份图文笔记。只保留有限的文字和定位，不写入磁盘。
    private const long SearchBudget = 20 * 1024 * 1024;
    private readonly object _searchGate = new();
    private readonly Dictionary<Guid, BufferedText> _searchText = [];
    private long _bufferSize;
    private int _searchEpoch;

    private readonly record struct StorageStamp(Guid Revision, long IndexTime, long IndexSize, long DataTime, long DataSize);
    private sealed record BufferedText(StorageStamp Stamp, Passage[] Parts, long Cost);

    public void ClearSearchText()
    {
        lock (_searchGate)
        {
            _searchEpoch++;
            _searchText.Clear();
            _bufferSize = 0;
        }
    }

    internal int BufferedDocumentCount
    {
        get { lock (_searchGate) return _searchText.Count; }
    }

    private void ForgetSearchText(Guid id)
    {
        lock (_searchGate)
        {
            if (_searchText.Remove(id, out var previous)) _bufferSize -= previous.Cost;
        }
    }

    private StorageStamp? StampFor(LibraryItem item)
    {
        if (item.Versions.FirstOrDefault() is not { } version) return null;
        var head = new FileInfo(Index(item.Id));
        var file = new FileInfo(VersionPath(item.Id, version.Slot));
        if (!head.Exists || !file.Exists) return null;
        return new(version.Stamp, head.LastWriteTimeUtc.Ticks, head.Length, file.LastWriteTimeUtc.Ticks, file.Length);
    }

    private Passage[] ReadPassages(LibraryItem item, CancellationToken token, int epoch, bool cache)
    {
        var stamp = cache ? StampFor(item) : null;
        if (stamp != null)
        {
            lock (_searchGate)
            {
                if (_searchEpoch == epoch && _searchText.TryGetValue(item.Id, out var found) &&
                    stamp.Value == found.Stamp) return found.Parts;
            }
        }

        var data = Load(item.Id);
        token.ThrowIfCancellationRequested();
        var parts = ExtractPassages(data, token).ToArray();
        if (stamp == null || parts.Length == 0) return parts;

        var cost = parts.Sum(p => 128L + (p.Text.Length + p.Label.Length + p.Block.Length) * 2L);
        if (cost > SearchBudget || StampFor(item) != stamp) return parts;
        lock (_searchGate)
        {
            token.ThrowIfCancellationRequested();
            if (_searchEpoch != epoch) return parts;
            if (_searchText.Remove(item.Id, out var prior)) _bufferSize -= prior.Cost;
            if (cost + _bufferSize <= SearchBudget && _searchText.Count < 512)
            {
                _searchText[item.Id] = new(stamp.Value, parts, cost);
                _bufferSize += cost;
            }
        }
        return parts;
    }
}
