using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Reading;

public sealed partial class StudyLibrary
{
    // 检索只留定位需要的文字与标识，不持有图像、PDF 对象、草稿和历史版本。
    private sealed record Passage(string Text, string Label, string Block = "", Guid? Image = null, Guid? Element = null);

    public IEnumerable<LibraryMatch> Search(IEnumerable<LibraryItem> entries, string query, CancellationToken token)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var cache = terms.Length > 0 && !Paused;
        if (!cache) ClearSearchText();
        var epoch = Volatile.Read(ref _searchEpoch);
        foreach (var item in entries)
        {
            token.ThrowIfCancellationRequested();
            if (terms.Length == 0) { yield return new(item, ""); continue; }
            var meta = string.Join(" ", item.Title, item.ShelfTitle, item.Type, item.Category, item.SourceGroup,
                string.Join(" ", item.Review?.Values ?? []));
            var needed = terms.Where(t => !meta.Contains(t, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (needed.Length == 0)
            {
                yield return new(item, ReadingGuide.Snippet(meta, terms[0], 96));
                continue;
            }

            Passage[] passages;
            try { passages = ReadPassages(item, token, epoch, cache); }
            catch (Exception error) when (StorageError(error)) { continue; }
            if (Locate(item, passages, needed, token) is { } match) yield return match;
        }
    }

    private static LibraryMatch? Locate(LibraryItem item, Passage[] passages, string[] needed, CancellationToken token)
    {
        // 所有词都必须命中同一篇文献。优先打开同时命中最多词的一处，平分时优先个人批注。
        var seen = new bool[needed.Length];
        var total = 0;
        var best = 0;
        Passage? target = null;
        var first = "";
        foreach (var passage in passages)
        {
            token.ThrowIfCancellationRequested();
            var hits = 0;
            var term = "";
            for (var i = 0; i < needed.Length; i++)
            {
                if (!passage.Text.Contains(needed[i], StringComparison.OrdinalIgnoreCase)) continue;
                if (!seen[i]) { seen[i] = true; total++; }
                if (hits++ == 0) term = needed[i];
            }
            if (hits <= best) continue;
            target = passage;
            first = term;
            best = hits;
            if (hits == needed.Length) break;
        }
        if (target == null || total != needed.Length) return null;
        var context = best < needed.Length ? "多处命中 · " + target.Label : target.Label;
        var excerpt = ReadingGuide.Snippet(target.Text, first, 96);
        return new(item, context + "　" + excerpt, target.Block, target.Image, target.Element);
    }

    private static IEnumerable<Passage> ExtractPassages(StudyData data, CancellationToken token)
    {
        if (data.Paper is { } book)
        {
            foreach (var note in book.Annotations)
            {
                token.ThrowIfCancellationRequested();
                yield return new($"{note.KindName} {note.Label} {note.Quote} {note.MarginTranslation} {note.Comment} {note.Markup?.SearchText}",
                    note.Locator + " · " + note.KindName, Image: note.Id);
            }
            var notes = book.Notes.ToLookup(n => n.BlockId);
            foreach (var note in book.Notes)
            {
                token.ThrowIfCancellationRequested();
                yield return new($"{note.Comment} {note.Analysis} {note.Origin} {note.Markup?.SearchText}", "段落笔记", note.BlockId);
            }
            foreach (var block in book.Layout.Blocks)
            {
                token.ThrowIfCancellationRequested();
                var text = string.IsNullOrEmpty(block.Translation) ? block.Text : block.Text + " " + block.Translation;
                foreach (var note in notes[block.Id]) text += $" {note.Comment} {note.Analysis}";
                var label = book.Layout.Kind == Core.Documents.DocumentKind.Pdf ? $"第 {block.PageNumber} 页" : "正文";
                yield return new(text, label, block.Id);
            }
            foreach (var term in book.Glossary)
            {
                token.ThrowIfCancellationRequested();
                yield return new($"{term.Source} {term.Target}", "文档术语");
            }
        }
        if (data.Notebook is not { } notebook) yield break;
        foreach (var element in notebook.Items)
        {
            token.ThrowIfCancellationRequested();
            yield return new(element.SearchText, element.KindLabel, Element: element.Id);
        }
    }
}
