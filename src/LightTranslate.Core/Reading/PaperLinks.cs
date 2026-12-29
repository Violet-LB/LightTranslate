using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public sealed record PaperLink(string Label, string TargetId, string Definition = "");

/// <summary>只依据当前文档的明示标记建索引。编号冲突时不猜目标，不查询外部文献。</summary>
public sealed class PaperLinks
{
    private static readonly Regex Mentions = Pattern(
        @"(?:\b(?<name>Figures?|Figs?\.?|Tables?|Tabs?\.?|Sections?|Sec\.?)\s*|(?<name>图|表)\s*)(?<number>[SA]?\d{1,4}(?:\.\d+)*|[IVX]{1,6}\b)(?:\([a-z]\)|[a-z]\b)?",
        RegexOptions.IgnoreCase);
    private static readonly Regex Heading = Pattern(@"^\s*(?<number>\d{1,4}(?:\.\d+)*|[IVX]{1,6})\.?\s+\S");
    private static readonly Regex Citation = Pattern(@"\[\s*\d{1,4}(?:\s*[,，–—-]\s*\d{1,4})*\s*\]");
    private static readonly Regex Reference = Pattern(@"^\s*(?:\[(?<index>\d{1,4})\]|(?<index>\d{1,4})[.])\s+\S");
    private static readonly Regex Acronyms = Pattern(@"\b[A-Z][A-Z0-9]{1,9}\b");
    private static readonly Regex Definitions = Pattern(@"\((?<short>[A-Z][A-Z0-9]{1,9})\)");
    private static readonly Regex Words = Pattern(@"[a-zA-Z0-9]+");
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
        { "of", "the", "a", "and", "for", "to", "in", "on", "by", "with", "from", "an", "at" };

    private readonly Dictionary<string, PaperLink?> _targets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PaperLink>> _outgoing = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<PaperLink>> _incoming = new(StringComparer.Ordinal);

    public PaperLinks(IReadOnlyList<DocumentBlock> blocks, CancellationToken token = default)
    {
        var bibliography = false;
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            var text = block.Text.Trim();
            if (ReadingGuide.IsHeading(block))
            {
                bibliography = text.EndsWith("References", StringComparison.OrdinalIgnoreCase) ||
                    text.EndsWith("Bibliography", StringComparison.OrdinalIgnoreCase) ||
                    text.EndsWith("参考文献", StringComparison.Ordinal);
                var heading = Heading.Match(text);
                if (heading.Success)
                {
                    var number = heading.Groups["number"].Value;
                    Add("节 " + number, block.Id);
                }
            }
            if (block.Kind is DocumentBlockKind.Reference || bibliography)
            {
                var reference = Reference.Match(text);
                if (reference.Success) Add("[" + reference.Groups["index"].Value + "]", block.Id);
                continue;
            }
            if (!ReadingGuide.CanTranslate(block)) continue;
            var prefix = Mentions.Match(text);
            if (prefix.Success && prefix.Index == 0 &&
                (block.Kind is DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption ||
                 (text.Length > prefix.Length && text[prefix.Length] is '.' or ':' or '：' or '．')))
                Add(Label(prefix), block.Id);

            foreach (Match match in Definitions.Matches(text))
            {
                var acronym = match.Groups["short"].Value;
                if (Expand(text, match.Index, acronym) is { } definition)
                    Add(acronym, block.Id, definition);
            }
        }
        foreach (var block in blocks.Where(ReadingGuide.CanTranslate))
        {
            token.ThrowIfCancellationRequested();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in Keys(block.Text))
            {
                if (!seen.Add(key) || !_targets.TryGetValue(key, out var target) ||
                    target is null || target.TargetId == block.Id) continue;
                Append(_outgoing, block.Id, target);
                Append(_incoming, target.TargetId, new PaperLink("提及 " + target.Label, block.Id));
                if (_outgoing[block.Id].Count >= 48) break;
            }
        }
    }

    public IReadOnlyList<PaperLink> From(string blockId) =>
        _outgoing.TryGetValue(blockId, out var list) ? list : [];

    public IReadOnlyList<PaperLink> To(string blockId) =>
        _incoming.TryGetValue(blockId, out var list) ? list : [];

    private static void Append(Dictionary<string, List<PaperLink>> links, string id, PaperLink link)
    {
        if (!links.TryGetValue(id, out var bucket)) links.Add(id, bucket = []);
        bucket.Add(link);
    }

    private void Add(string key, string id, string definition = "")
    {
        if (_targets.TryGetValue(key, out var previous))
        {
            if (previous is null || previous.TargetId == id ||
                (definition.Length > 0 && definition.Equals(previous.Definition, StringComparison.OrdinalIgnoreCase))) return;
            _targets[key] = null;
        }
        else _targets.Add(key, new PaperLink(key, id, definition));
    }

    private static string Label(Match match)
    {
        var name = match.Groups["name"].Value.ToLowerInvariant();
        var prefix = name.StartsWith('f') || name == "图" ? "图 " :
            name.StartsWith('s') ? "节 " : "表 ";
        return prefix + match.Groups["number"].Value.ToUpperInvariant();
    }

    private static IEnumerable<string> Keys(string text)
    {
        foreach (Match item in Mentions.Matches(text)) yield return Label(item);
        foreach (Match item in Citation.Matches(text))
        {
            foreach (var part in item.Value[1..^1].Split(',', '，'))
            {
                var endpoints = part.Split('-', '–', '—');
                if (!int.TryParse(endpoints[0], out var a)) continue;
                yield return $"[{a}]";
                if (endpoints.Length == 2 && int.TryParse(endpoints[1], out var b) && b - a < 40)
                    for (var i = a + 1; i <= b; i++) yield return $"[{i}]";
            }
        }
        foreach (Match item in Acronyms.Matches(text)) yield return item.Value;
    }

    private static string? Expand(string text, int position, string acronym)
    {
        if (position < 4 || !char.IsWhiteSpace(text[position - 1])) return null;
        var before = text[Math.Max(0, position - 160)..position].TrimEnd();
        var words = Words.Matches(before);
        var next = acronym.Length - 1;
        for (var i = words.Count - 1; i >= 0 && words.Count - i <= acronym.Length + 5; i--)
        {
            var word = words[i].Value;
            if (char.ToUpperInvariant(word[0]) == acronym[next]) next--;
            else if (!StopWords.Contains(word)) return null;
            if (next < 0)
            {
                var phrase = before[words[i].Index..];
                return phrase.IndexOfAny(['.', ';', ':', ',', '\n', '(', ')']) < 0 &&
                    phrase.Length > acronym.Length + 2 ? phrase : null;
            }
        }
        return null;
    }

    private static Regex Pattern(string pattern, RegexOptions flags = RegexOptions.None) =>
        new(pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | flags);
}
