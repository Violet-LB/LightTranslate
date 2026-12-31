using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public enum NoteElement { Section, Subheading, Text, Formula, Table, Excerpt, Figure, Comparison }

/// <summary>笔迹用于在轻译内继续编辑，白底图片用于独立阅读与跨应用导出。</summary>
public sealed record HandwrittenPage(byte[] Strokes, byte[] Preview);

/// <summary>收录时冻结原图、原译文和来源。之后修改整理稿不会回写论文或使出处漂移。</summary>
public sealed record NoteItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid EditStamp { get; init; } = Guid.NewGuid();
    public NoteElement Kind { get; init; }
    public string Title { get; init; } = "";
    public string Body { get; init; } = "";
    public string Quote { get; init; } = "";
    public string Translation { get; init; } = "";
    public string Source { get; init; } = "";
    public string Locator { get; init; } = "";
    public Guid Paper { get; init; }
    public string Block { get; init; } = "";
    public Guid? CropId { get; init; }
    public int OriginPage { get; init; }
    public Geometry.ScreenRect? OriginBounds { get; init; }
    public AnnotationKind? OriginKind { get; init; }
    public byte[]? Image { get; init; }
    public HandwrittenPage? Ink { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MarginMarkup? Markup { get; init; }
    public string? MethodSlot { get; init; }
    public MethodArchive? GuideArchive { get; init; }
    public IReadOnlyList<NoteItem> Panels { get; init; } = [];
    public IReadOnlyList<CellCitation> Citations { get; init; } = [];
    public bool IsVisual => Image is not null || Panels.Count > 0;
    public string Context { get; init; } = "";
    public string Table { get; init; } = "";
    public string KindLabel => Panels.Count > 0 ? $"图组（{Panels.Count}）" : Kind switch
    {
        NoteElement.Section => "一级标题", NoteElement.Subheading => "二级标题",
        NoteElement.Formula => "公式", NoteElement.Table => "数据表", NoteElement.Excerpt => "摘录",
        NoteElement.Figure => "原图", NoteElement.Comparison => "文献对比", _ => "正文"
    };
    public string Summary => !string.IsNullOrWhiteSpace(Title) ? Title :
        ReadingGuide.Snippet(FirstText(Body, Quote, Table, KindLabel), length: 52);
    public string Citation => string.Join("　", new[] { Source, Locator }.Where(s => s.Length > 0));
    public bool HasContent => Markup is { IsEmpty: false } || Ink != null || IsVisual ||
        FirstText(Body, Title, Quote, Translation, Table, Context, Source).Length > 0;
    public override string ToString() => Summary;
    public string SearchText => $"{(Ink == null ? "" : "手写笔记 ")}{Title} {Body} {Quote} {Translation} {Context} {Table} {Citation} " +
        Markup?.SearchText + " " + string.Join(" ", Panels.Select(p => p.SearchText)) + " " +
        string.Join(" ", Citations.Select(c => c.Mark + " " + c.Material.SearchText));

    public static NoteItem Group(IEnumerable<NoteItem> figures)
    {
        var items = figures.ToArray();
        if (items.Length < 2 || items.Any(i => !i.IsVisual))
            throw new InvalidDataException("请至少选择两个原页选区。");
        return new NoteItem { Kind = NoteElement.Figure, Title = "图表对照", Panels = items };
    }
    private static string FirstText(params string[] values) => values.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s)) ?? "";
}

public sealed record ResearchNotebook(string Title, IReadOnlyList<NoteItem> Items)
{
    public IReadOnlyDictionary<Guid, Guid> FeishuExport { get; init; } = new Dictionary<Guid, Guid>();

    public ResearchNotebook SelectRange(int mode, int current)
    {
        if (mode == 0) return this;
        if (mode == 3)
            return this with { Items = Items.Where(i => i.HasContent && FeishuExport.GetValueOrDefault(i.Id) != i.EditStamp).ToArray() };
        if (current < 0 || current >= Items.Count) return this with { Items = [] };
        if (mode == 2) return this with { Items = [Items[current]] };
        var start = current;
        while (start > 0 && Items[start].Kind != NoteElement.Section) start--;
        var stop = start + 1;
        while (stop < Items.Count && Items[stop].Kind != NoteElement.Section) stop++;
        return this with { Items = Items.Skip(start).Take(stop - start).ToArray() };
    }

    public ResearchNotebook MarkExported(ResearchNotebook exported)
    {
        var existing = Items.Select(i => i.Id).ToHashSet();
        var marks = FeishuExport.Where(kv => existing.Contains(kv.Key)).ToDictionary();
        foreach (var item in exported.Items.Where(i => i.HasContent && existing.Contains(i.Id))) marks[item.Id] = item.EditStamp;
        return this with { FeishuExport = marks };
    }

    public static ResearchNotebook New(string title) => new(title, []);
    public static ResearchNotebook Review(string title) => new(title,
    [
        new() { Kind = NoteElement.Section, Title = "研究问题" },
        new() { Kind = NoteElement.Text },
        new() { Kind = NoteElement.Section, Title = "方法与假设" },
        new() { Kind = NoteElement.Section, Title = "实验与证据" },
        new() { Kind = NoteElement.Section, Title = "局限与待验证问题" },
        new() { Kind = NoteElement.Section, Title = "对我的研究的启发" }
    ]);
    public ResearchNotebook Merge(int index)
    {
        if (index < 1 || index >= Items.Count || !Items[index].IsVisual || !Items[index-1].IsVisual) return this;
        var items = Items.ToList();
        var previous = items[index-1];
        var current = items[index];
        if (current.Panels.Count > 0) return this;
        items[index-1] = previous.Panels.Count > 0
            ? previous with { Panels = [..previous.Panels, current], EditStamp = Guid.NewGuid() } : NoteItem.Group([previous,current]);
        items.RemoveAt(index);
        return this with { Items = items };
    }

    public ResearchNotebook Split(int index)
    {
        if (index < 0 || index >= Items.Count || Items[index].Panels.Count == 0) return this;
        var items = Items.ToList();
        var combined = items[index];
        items.RemoveAt(index);
        var section = new NoteItem
        {
            Kind = NoteElement.Subheading,
            Title = combined.Title,
            Body = combined.Body,
            Ink = combined.Ink,
            Markup = combined.Markup
        };
        items.InsertRange(index, combined.Panels);
        if (section.HasContent) items.Insert(index, section);
        return this with { Items = items };
    }

    public ResearchNotebook Move(int from, int to)
    {
        if (from < 0 || to < 0 || from == to || from >= Items.Count || to >= Items.Count) return this;
        var items = Items.ToList();
        items.RemoveAt(from);
        items.Insert(to, Items[from]);
        return this with { Items = items.ToArray() };
    }
}

public sealed partial record PaperRecord(string Title, string Method, string Data, string Results, string Limits, string Question)
{
    public static readonly string[] Fields = ["方法", "数据集", "实验结果", "局限", "待验证"];
    public static PaperRecord Empty(string title) => new(title, "", "", "", "", "");
    public string[] Values => [Method, Data, Results, Limits, Question];

    public PaperRecord Add(int field, string text)
    {
        if (field < 0 || field >= Fields.Length || string.IsNullOrWhiteSpace(text)) return this;
        var values = Values;
        values[field] = string.Join("\n", new[] { values[field], text.Trim() }.Where(s => s.Length > 0));
        return SetValue(field, values[field]);
    }

    public static NoteItem TableFor(IEnumerable<PaperRecord> papers)
    {
        var rows = papers.ToArray();
        static string Cell(string s) => s.ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        var sources = rows.SelectMany((r, col) => r.ListCitations(col)).ToArray();
        var lines = new List<string> { "比较项\t" + string.Join("\t", rows.Select(r => Cell(r.Title))) };
        for (var i = 0; i < Fields.Length; i++)
            lines.Add(Fields[i] + "\t" + string.Join("\t", rows.Select(r => Cell(r.Values[i]))));
        return new() { Kind = NoteElement.Comparison, Title = "文献对比", Table = string.Join("\n", lines), Citations = sources };
    }
}

public sealed record NoteReference(string Id, string Locator, string Original, string Target, IReadOnlyList<string> Values);

public sealed record AnnotationEvidence(string CaptionId, string Translation, IReadOnlyList<NoteReference> References)
{
    private static readonly System.Text.RegularExpressions.Regex CitationNumbers = new(
        @"(?:\b(?:Figures?|Figs?\.?|Tables?|Tabs?\.?|Equation|Eq\.?|Section|Sec\.?)|[图表式])\s*\(?[SA]?\d+(?:\.\d+)*[A-Za-z]?\)?|\[\s*\d+(?:\s*[,，–—-]\s*\d+)*\s*\]",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant |
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    public static AnnotationEvidence Find(PageAnnotation item, IReadOnlyList<DocumentBlock> blocks, PaperLinks links)
    {
        if (item.IsMargin) return new AnnotationEvidence("",item.MarginTranslation,[]);
        var expected = item.Kind switch
        {
            AnnotationKind.Figure => DocumentBlockKind.FigureCaption,
            AnnotationKind.Table => DocumentBlockKind.TableCaption,
            AnnotationKind.Equation => DocumentBlockKind.Formula,
            _ => DocumentBlockKind.Body
        };
        var missing = new AnnotationEvidence("", "", []);
        if (string.IsNullOrWhiteSpace(item.Quote) || item.Kind == AnnotationKind.Area) return missing;
        var matches = blocks.Where(b => b.PageNumber == item.Page && b.Kind == expected &&
            string.Equals(b.Text.Trim(), item.Quote.Trim(), StringComparison.Ordinal)).Take(2).ToArray();
        if (matches.Length != 1) return missing;
        var caption = matches[0];
        var related = links.To(caption.Id).Select(l => l.TargetId).ToHashSet(StringComparer.Ordinal);
        var records = new List<NoteReference>();
        foreach (var (block, index) in blocks.Select((b, i) => (b, i)))
        {
            if (!related.Contains(block.Id) || block.Id == caption.Id) continue;
            var prose = CitationNumbers.Replace(block.Text, " ");
            var values = TranslationReview.Extract(prose).Distinct().Take(12).ToArray();
            records.Add(new(block.Id, $"第 {block.PageNumber} 页 · 段 {index + 1}",
                block.Text, block.Translation ?? "", values));
        }
        return new(caption.Id, caption.Translation ?? "", records);
    }
}
