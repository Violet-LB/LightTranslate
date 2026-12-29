using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public sealed record TermUse(int Index, string Form, string Original, string Translation, bool Exact, bool Different);

/// <summary>在已解析的原文中定位用法。词形候选只供阅读参考，不向翻译引擎隐式扩大锁词范围。</summary>
public static class TermConcordance
{
    private static readonly char[] Separators = [' ', '\t', '\r', '\n', '\u00a0','-', '\u2010', '\u2011','\u2013'];
    private static bool Latin(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    public static TermUse[] Find(IReadOnlyList<DocumentBlock> blocks, string source, string target,
        CancellationToken cancellationToken = default)
    {
        source = source.Trim();
        target = target.Trim();
        if (source.Length is 0 or > 96 || source.Any(char.IsControl)) return [];
        var exact = new GlossaryEntry(source,target);
        var desired = new GlossaryEntry(target,"");
        var options = Shapes(source);
        var found = new List<TermUse>();
        for (var i = 0; i < blocks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = blocks[i];
            if (string.IsNullOrWhiteSpace(row.Text)) continue;
            var index = exact.Position(row.Text);
            var strict = index >= 0;
            var form = strict ? row.Text.Substring(index,source.Length) : "";
            if (!strict && options is not null)
            {
                foreach (Match match in options.Matches(row.Text))
                {
                    if (match.Index > 0 && Latin(row.Text[match.Index-1]) ||
                        match.Index + match.Length < row.Text.Length && Latin(row.Text[match.Index+match.Length])) continue;
                    index = match.Index;
                    form = match.Value;
                    break;
                }
            }
            if (index < 0) continue;
            var translated = row.Translation ?? "";
            var hit = target.Length == 0 ? -1 : desired.Position(translated);
            var different = strict && hit < 0 && target.Length > 0 && translated.Trim().Length > 0;
            found.Add(new(i,form,Around(row.Text,index,form.Length,109),
                Around(translated,Math.Max(0,hit),hit >= 0 ? target.Length : 0,75), strict, different));
        }
        return found.ToArray();
    }

    private static string Around(string source, int index, int size, int length)
    {
        if (source.Length == 0) return "";
        var start = Math.Clamp(index - (length - size)/2,0,Math.Max(0,source.Length-length));
        var end = Math.Min(source.Length,Math.Max(start+length,index+size));
        if (start > 0 && start < source.Length && char.IsLowSurrogate(source[start])) start--;
        if (end < source.Length && end > 0 && char.IsHighSurrogate(source[end-1])) end++;
        return (start > 0 ? "…" : "") + ReadingGuide.Snippet(source[start..end], length: length+24)
            + (end < source.Length ? "…" : "");
    }

    private static Regex? Shapes(string source)
    {
        var tokens = source.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        // 忽略缩写、变量、数学式以及数字范围。仅试探常规英语名词词尾和空格/连字符差异。
        if (tokens.Length == 0 || tokens.Length > 10 || tokens.Any(t => !t.All(char.IsAsciiLetter)) ||
            tokens.Sum(t => t.Length) < 4 || !char.IsAsciiLetter(source[0]) || !char.IsAsciiLetter(source[^1])) return null;
        var last = tokens[^1].ToLowerInvariant();
        var alternate = "";
        if (last.Length >= 4 && !tokens[^1].All(char.IsUpper) &&
            !last.EndsWith("is") && !last.EndsWith("us") && !last.EndsWith("ss") && !last.EndsWith("ics"))
        {
            if (last.EndsWith("ies") && last.Length > 4) alternate = last[..^3] + "y";
            else if (last.EndsWith("xes") || last.EndsWith("ches") || last.EndsWith("shes") || last.EndsWith("sses"))
                alternate = last[..^2];
            else if (last.EndsWith('s')) alternate = last[..^1];
            else if (last.EndsWith('y') && !"aeiou".Contains(last[^2])) alternate = last[..^1] + "ies";
            else if (last.EndsWith('x') || last.EndsWith("ch") || last.EndsWith("sh")) alternate = last + "es";
            else if (!last.EndsWith("ing") && !last.EndsWith("ed")) alternate = last + "s";
        }
        if (alternate.Length == 0 && tokens.Length == 1) return null;
        if (alternate.Length > 0) tokens[^1] = "(?:" + string.Join("|", new[] { tokens[^1], alternate }.OrderByDescending(s => s.Length)) + ")";
        return new Regex(string.Join(@"[\s\u2010\u2011\u2013-]+",tokens),
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);
    }
}
