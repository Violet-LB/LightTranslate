namespace LightTranslate.Core.Text;

public enum MathTextKind { Text, InlineMath, DisplayMath }

public sealed record MathTextPart(MathTextKind Kind, string Content, string Source);

public static class MathTextParser
{
    private static readonly string[] ExplicitOperators =
    [
        @"\frac", @"\tfrac", @"\dfrac", @"\sqrt", @"\sum", @"\prod", @"\int", @"\lim",
        @"\mathbb", @"\mathcal", @"\mathbf", @"\operatorname", @"\boxed", @"\argmax", @"\argmin"
    ];

    public static IReadOnlyList<MathTextPart> Parse(string text) => Parse(text, forDisplay: false);

    // 只扩大显示和排版范围，不改变模型请求中的受保护片段，也不重写用户的源码。
    public static IReadOnlyList<MathTextPart> ParseForDisplay(string text) => Parse(text, forDisplay: true);

    public static bool MayContainMath(string text) =>
        text.AsSpan().IndexOfAny('$', '\\', (char)96) >= 0 || text.Contains("~~~", StringComparison.Ordinal);

    public static bool HasDisplayFormula(string text) =>
        MayContainMath(text) && ParseForDisplay(text).Any(p => p.Kind != MathTextKind.Text);

    // 在公式条目中可以只写表达式。保留已有的分隔符和独立环境，避免二次套入 $$。
    public static string AsFormulaEntry(string text)
    {
        var start = text.AsSpan().TrimStart();
        if (start.IsEmpty || start[0] is '$' or (char)96 || start.StartsWith("~~~", StringComparison.Ordinal) ||
            start.StartsWith(@"\(", StringComparison.Ordinal) || start.StartsWith(@"\[", StringComparison.Ordinal) ||
            start.StartsWith(@"\\(", StringComparison.Ordinal) || start.StartsWith(@"\\[", StringComparison.Ordinal) ||
            start.StartsWith(@"\begin{", StringComparison.Ordinal)) return text;
        return "$$" + text + "$$";
    }

    private static IReadOnlyList<MathTextPart> Parse(string text, bool forDisplay)
    {
        var parts = new List<MathTextPart>();
        var bareLines = forDisplay && text.Contains('\\') && !text.Contains((char)96) &&
            !text.Contains("~~~", StringComparison.Ordinal);
        var unclosed = new HashSet<string>(StringComparer.Ordinal);
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            if (bareLines && unclosed.Count == 0 && (index == 0 || text[index - 1] == '\n') &&
                TryFormulaLine(text.AsSpan(index), out var formula))
            {
                if (index > start) parts.Add(new(MathTextKind.Text, text[start..index], text[start..index]));
                parts.Add(new(MathTextKind.DisplayMath, formula.Trim(), formula));
                index += formula.Length - 1;
                start = index + 1;
                continue;
            }
            // 代码中的美元符号和反斜杠必须保留原样。
            if (text[index] is '`' or '~' && !IsEscaped(text, index))
            {
                var count = 1;
                while (index + count < text.Length && text[index + count] == text[index]) count++;
                if (text[index] == '`' || count >= 3)
                {
                    var marker = new string(text[index], count);
                    var close = text.IndexOf(marker, index + count, StringComparison.Ordinal);
                    if (forDisplay && close > index + count && count >= 3 &&
                        FencedMath(text.AsSpan(index + count, close - index - count), out var math))
                    {
                        if (index > start) parts.Add(new(MathTextKind.Text, text[start..index], text[start..index]));
                        parts.Add(new(MathTextKind.DisplayMath, math, text[index..(close + count)]));
                        start = close + count;
                    }
                    index = close < 0 ? text.Length : close + count - 1;
                    continue;
                }
            }
            if (text[index] != '$' && text[index] != '\\') continue;
            if (text[index] == '$' && IsEscaped(text, index)) continue;
            var opening = text.AsSpan(index);
            if (forDisplay && opening.StartsWith(@"\begin{", StringComparison.Ordinal) &&
                TryEnvironment(opening, out var length))
            {
                if (index > start) parts.Add(new(MathTextKind.Text, text[start..index], text[start..index]));
                var environment = text.Substring(index, length);
                parts.Add(new(MathTextKind.DisplayMath, environment, environment));
                index += length - 1;
                start = index + 1;
                continue;
            }
            if (forDisplay && opening.StartsWith(@"\\", StringComparison.Ordinal) &&
                opening.Length >= 3 && opening[2] is '(' or '[')
            {
                var close = opening[2] == '(' ? @"\\)" : @"\\]";
                var stop = unclosed.Contains(close) ? -1 : text.IndexOf(close, index + 3, StringComparison.Ordinal);
                if (stop < 0) unclosed.Add(close);
                if (stop > index + 3)
                {
                    if (index > start) parts.Add(new(MathTextKind.Text, text[start..index], text[start..index]));
                    var body = text[(index + 3)..stop].Replace(@"\\", @"\", StringComparison.Ordinal);
                    parts.Add(new(opening[2] == '(' ? MathTextKind.InlineMath : MathTextKind.DisplayMath,
                        body.Trim(), text[index..(stop + 3)]));
                    index = stop + 2;
                    start = index + 1;
                    continue;
                }
            }
            if (opening.StartsWith(@"\\", StringComparison.Ordinal)) { index++; continue; }
            var delimiter = opening.StartsWith("$$", StringComparison.Ordinal) ? "$$"
                : opening.StartsWith(@"\[", StringComparison.Ordinal) ? @"\["
                : opening.StartsWith(@"\(", StringComparison.Ordinal) ? @"\("
                : text[index] == '$' ? "$" : null;
            if (delimiter is null) continue;
            var closing = delimiter == @"\[" ? @"\]" : delimiter == @"\(" ? @"\)" : delimiter;
            var bodyStart = index + delimiter.Length;
            var end = unclosed.Contains(closing) ? -1 : text.IndexOf(closing, bodyStart, StringComparison.Ordinal);
            while (end >= 0 && IsEscaped(text, end))
                end = text.IndexOf(closing, end + closing.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                unclosed.Add(closing);
                // 未闭合的公式可能仍在流式生成，不能消费掉半个 $$ 分隔符。
                index += delimiter.Length - 1;
                continue;
            }
            var content = text[bodyStart..end];
            if (string.IsNullOrWhiteSpace(content) ||
                delimiter == "$" && (char.IsWhiteSpace(content[0]) ||
                    char.IsWhiteSpace(content[^1]) || content.Contains('\n')) &&
                    !LooksLikeSpacedMath(content) && !(forDisplay && MoreSpacedMath(content)) ||
                delimiter == "$" && end + 1 < text.Length && char.IsDigit(text[end + 1]))
                continue;
            if (index > start)
                parts.Add(new MathTextPart(MathTextKind.Text, text[start..index], text[start..index]));
            var source = text[index..(end + closing.Length)];
            parts.Add(new MathTextPart(
                delimiter is "$$" or @"\[" ? MathTextKind.DisplayMath : MathTextKind.InlineMath,
                content.Trim(), source));
            index = end + closing.Length - 1;
            start = index + 1;
        }
        if (start < text.Length)
            parts.Add(new MathTextPart(MathTextKind.Text, text[start..], text[start..]));
        return parts;
    }

    // 只识别含有明确数学运算符的独立行。普通行文、文件路径、代码和未闭合的流式片段保持原状。
    private static bool TryFormulaLine(ReadOnlySpan<char> source, out string formula)
    {
        formula = "";
        var line = source[..Math.Min(source.Length, 2001)];
        var end = line.IndexOfAny('\n', '\r');
        if (end >= 0) line = line[..end];
        if (line.Length is < 4 or > 2000 || !line.Contains('\\') || line.IndexOfAny('$', ':', ';') >= 0 ||
            line.Contains(@"\begin", StringComparison.Ordinal) || line.Contains(@"\end", StringComparison.Ordinal) ||
            line.Contains(@"\(", StringComparison.Ordinal) || line.Contains(@"\[", StringComparison.Ordinal) ||
            line.Contains(@"\\", StringComparison.Ordinal)) return false;
        var supported = false;
        var depth = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\')
            {
                var start = i++;
                if (i >= line.Length) return false;
                if (!char.IsAsciiLetter(line[i])) continue;
                while (i + 1 < line.Length && char.IsAsciiLetter(line[i + 1])) i++;
                var command = line[start..(i + 1)];
                foreach (var candidate in ExplicitOperators)
                    if (command.SequenceEqual(candidate)) { supported = true; break; }
                continue;
            }
            if (line[i] == '{') depth++;
            else if (line[i] == '}' && --depth < 0) return false;
            else if (depth == 0 && (line[i] is >= '\u3400' and <= '\u9fff' or '。' or '，' or '：' or '；' ||
                i >= 2 && char.IsAsciiLetter(line[i]) && char.IsAsciiLetter(line[i - 1]) && char.IsAsciiLetter(line[i - 2])))
                return false;
        }
        if (!supported || depth != 0 || line.TrimEnd()[^1] is '=' or '_' or '^' or '\\') return false;
        formula = line.ToString();
        return true;
    }

    private static bool MoreSpacedMath(string source)
    {
        var text = source.Trim();
        if (text.Length == 0 || text.Contains("\n\n", StringComparison.Ordinal)) return false;
        if (text.Contains(@"\text{", StringComparison.Ordinal)) return true;
        return text.Any(char.IsAsciiLetter) && text.IndexOfAny(['+', '-', '*', '/', '±', '×']) >= 0 &&
            text.All(c => char.IsAsciiLetterOrDigit(c) || " +-*/()±×.".Contains(c)) &&
            text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => word.Count(char.IsAsciiLetter) <= 2);
    }

    private static bool FencedMath(ReadOnlySpan<char> body, out string math)
    {
        math = "";
        var line = body.IndexOf('\n');
        if (line is <= 0 or > 32) return false;
        var type = body[..line].Trim();
        if (!type.Equals("math", StringComparison.OrdinalIgnoreCase) &&
            !type.Equals("latex", StringComparison.OrdinalIgnoreCase)) return false;
        body = body[(line + 1)..].Trim();
        if (body.IsEmpty || body.Length > 8000 || body.Contains(@"\documentclass", StringComparison.Ordinal) ||
            body.Contains(@"\begin{document}", StringComparison.Ordinal)) return false;
        var parts = Parse(body.ToString());
        if (parts.Count > 1) return false;
        math = parts[0].Content;
        return true;
    }

    private static bool TryEnvironment(ReadOnlySpan<char> text, out int length)
    {
        length = 0;
        var end = text[..Math.Min(32, text.Length)].IndexOf('}');
        if (end < 8) return false;
        var name = text[7..end];
        if (name.TrimEnd('*') is not ("equation" or "aligned" or "align" or "gather" or "gathered" or
            "split" or "cases" or "dcases" or "multline" or "multlined" or "alignat" or "alignedat" or
            "matrix" or "pmatrix" or "bmatrix" or "Bmatrix" or "Vmatrix" or "vmatrix" or
            "smallmatrix" or "array")) return false;
        var close = @"\end{" + name.ToString() + "}";
        var at = text[..Math.Min(text.Length, 8050)].IndexOf(close, StringComparison.Ordinal);
        if (at <= end + 1) return false;
        length = at + close.Length;
        return true;
    }

    private static bool LooksLikeSpacedMath(string content)
    {
        var trimmed = content.Trim();
        if (trimmed.Any(character => character is >= '\u3400' and <= '\u9fff') ||
            trimmed.Contains("\n\n", StringComparison.Ordinal)) return false;
        return trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]) ||
            trimmed.IndexOfAny(['\\', '_', '^', '=', '<', '>', '≤', '≥']) >= 0;
    }

    private static bool IsEscaped(string text, int position)
    {
        var slashes = 0;
        for (var index = position - 1; index >= 0 && text[index] == '\\'; index--) slashes++;
        return slashes % 2 == 1;
    }
}
