using System.Security.Cryptography;
using System.Text;

namespace LightTranslate.Core.Reading;

/// <summary>同一篇论文的各次阅读汇入一本独立研究笔记。只有读者动笔或明确整理时才加入内容。</summary>
public sealed class MethodNotebook
{
    private readonly string _title;
    private readonly Guid _paper;
    public ResearchNotebook Book { get; private set; }

    public MethodNotebook(string title, Guid paper, ResearchNotebook? previous = null)
    {
        _title = title;
        _paper = paper;
        Book = previous ?? ResearchNotebook.New("方法笔记 · " + ReadingGuide.Snippet(title, length: 90));
    }

    public static string SourceKey(ReadingSnapshot document, Guid id)
    {
        if (!string.IsNullOrWhiteSpace(document.SourceDigest)) return "pdf:" + document.SourceDigest;
        if (id != Guid.Empty) return "item:" + id.ToString("N");
        var description = string.Join("\n", document.Layout.Blocks.Select(b => b.Text));
        return "text:" + Fingerprint(document.Layout.Title + "\n" + description);
    }

    private static string Fingerprint(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Section(MethodGuide guide) => "method/" + (guide.Figure?.Id ?? "article");
    private static string Slot(MethodGuide guide, MethodStep step) => Section(guide) + "/mine/" + step.Title;

    public NoteItem? Find(MethodGuide guide, MethodStep step) =>
        Book.Items.FirstOrDefault(i => i.MethodSlot == Slot(guide, step));

    public MethodArchive? Archive(MethodGuide guide) =>
        Book.Items.FirstOrDefault(i => i.MethodSlot == Section(guide))?.GuideArchive;

    private static void PreserveLesson(List<NoteItem> entries, MethodGuide guide, MethodLesson? lesson, string title)
    {
        if (lesson?.Generated != true) return;
        var i = entries.FindIndex(e => e.MethodSlot == Section(guide));
        var previous = entries[i];
        if (title.Length == 0) title = previous.GuideArchive?.LastTitle ?? "";
        entries[i] = previous with { GuideArchive = MethodArchive.Capture(lesson, title) };
    }

    public bool Write(MethodGuide guide, MethodStep step, string body, HandwrittenPage? ink, byte[]? picture,
        MethodLesson? lesson = null)
    {
        var prior = Find(guide, step);
        if (prior == null && string.IsNullOrWhiteSpace(body) && ink == null) return false;
        if (prior != null && prior.Body == body && prior.Ink == ink) return false;
        var entries = Book.Items.ToList();
        AddSection(entries, guide, picture);
        PreserveLesson(entries, guide, lesson, step.Title);
        var note = prior ?? new NoteItem
        {
            MethodSlot = Slot(guide, step),
            Kind = NoteElement.Text,
            Title = step.Title + " · 我的理解",
            Source = _title,
            Paper = _paper,
            Block = step.Source?.BlockId ?? "",
            OriginPage = step.Source?.Page ?? guide.Figure?.Page ?? 0,
            Locator = step.Source?.Reference ?? "",
            Quote = step.Quote
        };
        var revised = note with { Body = body, Ink = ink, EditStamp = Guid.NewGuid() };
        if (prior != null) entries[entries.IndexOf(prior)] = revised;
        else Insert(entries, guide, revised);
        Book = Book with { Items = entries.ToArray() };
        return true;
    }

    // 人工编辑过的条目优先保留。再次整理相同讲解不会写入两次，也不替换用户修订稿。
    public int Collect(MethodGuide guide, MethodLesson lesson, byte[]? picture, ReadingSnapshot document)
    {
        var entries = Book.Items.ToList();
        var before = entries.Count;
        AddSection(entries, guide, picture);
        PreserveLesson(entries, guide, lesson, "");
        var label = guide.Figure?.Label ?? "论文方法";
        var body = lesson.ForNote(label, includeTitle: false);
        var slot = Section(guide) + "/guide/" + Fingerprint(body);
        if (!entries.Any(e => e.MethodSlot == slot))
            Insert(entries, guide, new NoteItem
            {
                Kind = NoteElement.Text,
                Title = label + (lesson.Generated ? " · 中文串讲（模型生成，需核对）" :
                    lesson.Teaching ? " · 中文串讲（教学讲稿）" : " · 原文导读"),
                Body = body,
                MethodSlot = slot,
                Paper = _paper,
                Block = guide.Sources.FirstOrDefault()?.BlockId ?? "",
                OriginPage = guide.Figure?.Page ?? 0
            });

        var materials = NotebookMaterial.Collect(document, _paper);
        foreach (var material in materials)
        {
            var key = "paper/" + (material.CropId?.ToString("N") ?? material.Block);
            if (entries.Any(e => e.MethodSlot == key)) continue;
            var samePicture = material.Image != null && entries.Any(e =>
                e.Image != null && e.Image.AsSpan().SequenceEqual(material.Image));
            if (samePicture && string.IsNullOrWhiteSpace(material.Body) &&
                string.IsNullOrWhiteSpace(material.Translation)) continue;
            entries.Add(material with
            {
                MethodSlot = key,
                Image = samePicture ? null : material.Image,
                Kind = samePicture ? NoteElement.Excerpt : material.Kind
            });
        }
        Book = Book with { Items = entries.ToArray() };
        return entries.Count - before;
    }

    private static void Insert(List<NoteItem> entries, MethodGuide guide, NoteItem note)
    {
        var section = Section(guide);
        var last = entries.FindLastIndex(i => i.MethodSlot == section ||
            i.MethodSlot?.StartsWith(section + "/", StringComparison.Ordinal) == true);
        entries.Insert(last < 0 ? entries.Count : last + 1, note);
    }

    private void AddSection(List<NoteItem> entries, MethodGuide guide, byte[]? picture)
    {
        var key = Section(guide);
        if (entries.Any(e => e.MethodSlot == key)) return;
        var f = guide.Figure;
        entries.Add(new NoteItem
        {
            MethodSlot = key,
            Kind = picture == null ? NoteElement.Section : NoteElement.Figure,
            Title = f == null ? "论文方法" : f.Label + " · 第 " + f.Page + " 页",
            Image = picture,
            Source = _title,
            Paper = _paper,
            Block = f?.Caption?.Id ?? f?.Graphic?.Id ?? guide.Sources.FirstOrDefault()?.BlockId ?? "",
            OriginPage = f?.Page ?? 0,
            OriginBounds = f?.Bounds,
            Locator = f?.Label ?? "",
            Quote = f?.Caption?.Text ?? "",
            Translation = f?.Caption?.Translation ?? ""
        });
    }
}
