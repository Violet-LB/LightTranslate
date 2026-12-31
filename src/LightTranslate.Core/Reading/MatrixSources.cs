namespace LightTranslate.Core.Reading;

// 证据是采集时的快照。正文矩阵只展示文字，编号由导出副本的列次序决定。
public sealed record CellEvidence(Guid Key, int Field, NoteItem Material, bool WithImage)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool WithMarkup { get; init; }
}
public sealed record CellCitation(string Code, int Row, int Column, NoteItem Material)
{
    public string Mark => $"〔{Code}〕";
    public string Field => Row > 0 && Row <= PaperRecord.Fields.Length ? PaperRecord.Fields[Row - 1] : "对比记录";
    public string Heading => $"{Mark} {Field}　{(Material.Title.Length > 0 ? Material.Title : NoteSources.Kind(Material))}";
    public override string ToString() => Heading;
}

public sealed partial record PaperRecord
{
    public Guid Revision { get; init; }
    public IReadOnlyList<CellEvidence> Evidence { get; init; } = [];

    public PaperRecord SetValue(int field, string text) => field switch
    {
        0 => this with { Method = text }, 1 => this with { Data = text },
        2 => this with { Results = text }, 3 => this with { Limits = text },
        4 => this with { Question = text }, _ => this
    };

    public PaperRecord Attach(int field, NoteItem material, bool append = false)
    {
        if (field < 0 || field >= Fields.Length || material.Paper == Guid.Empty ||
            material.CropId == null && (material.Block.Length == 0 || material.Quote.Length == 0) ||
            material.Panels.Count > 0 || material.Citations.Count > 0) return this;
        if (Evidence.Any(e => e.Field == field && NoteSources.Match(e.Material,material) == SourceMatch.Same))
            return this;
        var pin = new CellEvidence(Guid.NewGuid(), field, material, material.Image is { Length: > 0 })
        {
            WithMarkup = material.Markup is { IsEmpty: false }
        };
        var next = this with { Evidence = [.. Evidence, pin] };
        if (!append) return next;
        var text = material.Body.Length > 0 ? material.Body : material.Quote.Length > 0 ? material.Quote : material.Title;
        return next.Add(field, text + "（" + material.Locator + "）");
    }

    public PaperRecord Detach(Guid key) => this with { Evidence = Evidence.Where(p => p.Key != key).ToArray() };

    public static string Code(int column, int ordinal) => $"{(char)('A' + column)}{ordinal + 1}";

    public IEnumerable<CellCitation> ListCitations(int column)
    {
        for (var i = 0; i < Evidence.Count; i++)
        {
            var e = Evidence[i];
            yield return new(Code(column,i), e.Field+1, column+1, e.Material);
        }
    }

    // 编辑表格永远不修改证据和编号。只在预览与导出副本上写入可查找的纯文本标记。
    public static string WithCitations(NoteItem table)
    {
        if (table.Citations.Count == 0) return table.Table;
        var rows = table.Table.ReplaceLineEndings("\n").Split('\n').Select(r => r.Split('\t')).ToArray();
        foreach (var citation in table.Citations)
        {
            if (citation.Row < 1 || citation.Column < 1 || citation.Row >= rows.Length || citation.Column >= rows[citation.Row].Length)
                throw new InvalidDataException("文献对比表的证据位置与表格不一致，请检查原表。");
            ref string cell = ref rows[citation.Row][citation.Column];
            cell = (cell + " " + citation.Mark).Trim();
        }
        return string.Join("\n", rows.Select(r => string.Join("\t",r)));
    }
}
