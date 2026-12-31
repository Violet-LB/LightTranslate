using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public static class NotebookMaterial
{
    public static NoteItem FromImage(ReadingSnapshot doc, Guid paper, PageAnnotation image,
        AnnotationEvidence evidence, bool includeReferences)
    {
        var linked = includeReferences
            ? string.Join("\n", evidence.References.Select(r => r.Locator + "　" + r.Original +
                (r.Target.Length > 0 ? "\n" + r.Target : ""))) : "";
        return new NoteItem
        {
            Kind = NoteElement.Figure, Paper = paper, Block = evidence.CaptionId, CropId = image.Id,
            Source = DisplayTitle(doc), Locator = image.Locator + " · " + image.KindName,
            OriginPage = image.Page, OriginBounds = image.Bounds, OriginKind = image.Kind,
            Image = image.Image, Quote = image.Quote, Translation = evidence.Translation, Context = linked,
            Title = image.DisplayLabel,
            Body = image.Comment,
            Markup = image.Markup
        };
    }

    public static NoteItem FromText(ReadingSnapshot doc, Guid paper, DocumentBlock block, int index,
        ReadingNote? note = null, string selection = "")
    {
        var source = selection.Length > 0 ? selection : note?.Excerpt ?? "";
        if (string.IsNullOrWhiteSpace(source) || !block.Text.Contains(source, StringComparison.Ordinal))
            source = block.Text;
        var locator = doc.Layout.Kind == DocumentKind.Pdf ? $"第 {block.PageNumber} 页 · 段 {index + 1}" : $"第 {index + 1} 段";
        var linked = new List<string>();
        if (note?.RelatedBlockId is { Length: > 0 } related)
        {
            var peer = doc.Layout.Blocks.FirstOrDefault(b => b.Id == related);
            if (peer is not null && !string.IsNullOrWhiteSpace(peer.Text))
            {
                var refLabel = doc.Layout.Kind == DocumentKind.Pdf ? $"第 {peer.PageNumber} 页" : "同篇对读";
                linked.Add(refLabel + "　" + peer.Text);
                if (peer.Translation is { Length: > 0 }) linked.Add(peer.Translation);
            }
        }
        if (note?.OtherPaper is { } other)
        {
            linked.Add(other.Title + "　" + other.Location + "　" + other.Original);
            if (other.Translation.Length > 0) linked.Add(other.Translation);
        }
        return new NoteItem
        {
            Context = string.Join("\n", linked),
            Kind = NoteElement.Excerpt, Paper = paper, Block = block.Id, Source = DisplayTitle(doc),
            OriginPage = block.PageNumber,
            Locator = locator,
            Title = note?.Category ?? "",
            Body = note?.Comment ?? "",
            Markup = note?.Markup,
            Quote = source, Translation = block.Text == source ? block.Translation ?? "" :
                string.IsNullOrEmpty(block.Translation) ? "" : "（所在段）" + block.Translation
        };
    }

    public static string DisplayTitle(ReadingSnapshot doc) =>
        !string.IsNullOrWhiteSpace(doc.Layout.Title) ? doc.Layout.Title :
        string.IsNullOrWhiteSpace(doc.Layout.SourcePath) ? "片段研读" : Path.GetFileNameWithoutExtension(doc.Layout.SourcePath);

    public static NoteItem[] Collect(ReadingSnapshot doc, Guid paper, bool references = true)
    {
        var visible = ReadingGuide.VisibleBlocks(doc.Layout);
        var links = new PaperLinks(visible);
        var notes = doc.Notes.ToDictionary(n => n.BlockId);
        var list = doc.Annotations.Select(image => FromImage(doc, paper, image,
            AnnotationEvidence.Find(image, visible, links), references)).ToList();
        for (var index = 0; index < visible.Count; index++)
        {
            var b = visible[index];
            if (notes.TryGetValue(b.Id, out var note)) list.Add(FromText(doc, paper, b, index, note));
        }
        return list.ToArray();
    }
}
