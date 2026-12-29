using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Reading;

/// <summary>仅保存用户点过“收集”的文字，可将多个窗口里的段落打包送进一次研读。</summary>
public sealed class ExcerptTray
{
    private sealed record Excerpt(string Source, string? Translation, string Origin, TranslationDirection Direction);
    private readonly List<Excerpt> _items = [];
    public const int Capacity = 60;
    public int Count => _items.Count;

    public string Add(string source, string? translation, string origin, TranslationDirection direction)
    {
        source = source.Trim();
        if (source.Length == 0) return "本次没有可收集的文字。";
        if (source.Length > 32000) return "所选内容太长，请分段收集。";
        var index = _items.FindIndex(item => item.Source == source && item.Direction == direction);
        if (index >= 0)
        {
            if (!string.IsNullOrWhiteSpace(translation) && string.IsNullOrWhiteSpace(_items[index].Translation))
                _items[index] = _items[index] with { Translation = translation };
            return $"已在摘录夹中，共 {Count} 段";
        }
        if (Count >= Capacity) return "摘录夹已满，请先整理。";
        _items.Add(new(source, translation, origin, direction));
        return $"已收集 {Count} 段";
    }

    public ReadingSnapshot? Snapshot()
    {
        if (_items.Count == 0) return null;
        var blocks = _items.Select((item, index) => new DocumentBlock
        {
            Id = "clip-" + index, PageNumber = 1, ReadingOrder = index, Kind = DocumentBlockKind.Body,
            Rect = new ScreenRect(0, 50 * index, 640, 45), Text = item.Source,
            Translation = item.Translation, Direction = item.Direction,
            SourceHash = DocumentBlock.ComputeSourceHash(item.Source, DocumentBlockKind.Body, index),
            Status = string.IsNullOrWhiteSpace(item.Translation) ? DocumentBlockStatus.Pending : DocumentBlockStatus.Done
        }).ToArray();
        return new ReadingSnapshot
        {
            Layout = new DocumentLayout
            {
                Kind = DocumentKind.Markdown, Title = "划词摘录", Blocks = blocks,
                BodyFontSize = 14, Pages = [new DocumentPageInfo(1, new ScreenRect(0, 0, 640, blocks.Length * 50))],
                Warnings = ["摘录已移入当前窗口，尚未写入磁盘。Ctrl+S 保存，导出笔记可选 Word、PDF 或 Markdown。"]
            },
            Notes = _items.Select((item, i) => new ReadingNote(blocks[i].Id, "要点", "")
                { Origin = item.Origin }).ToArray()
        };
    }

    public void Clear() => _items.Clear();
}
