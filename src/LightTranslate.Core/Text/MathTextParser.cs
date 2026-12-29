namespace LightTranslate.Core.Text;

public enum MathTextKind { Text, InlineMath, DisplayMath }

public sealed record MathTextPart(MathTextKind Kind, string Content, string Source);

public static class MathTextParser
{
    public static IReadOnlyList<MathTextPart> Parse(string text)
    {
        var parts = new List<MathTextPart>();
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            // 代码中的美元符号和反斜杠必须保留原样。
            if (text[index] is '`' or '~' && !IsEscaped(text, index))
            {
                var count = 1;
                while (index + count < text.Length && text[index + count] == text[index]) count++;
                if (text[index] == '`' || count >= 3)
                {
                    var marker = new string(text[index], count);
                    var close = text.IndexOf(marker, index + count, StringComparison.Ordinal);
                    index = close < 0 ? text.Length : close + count - 1;
                    continue;
                }
            }
            if (IsEscaped(text, index)) continue;
            var opening = text.AsSpan(index);
            var delimiter = opening.StartsWith("$$", StringComparison.Ordinal) ? "$$"
                : opening.StartsWith(@"\[", StringComparison.Ordinal) ? @"\["
                : opening.StartsWith(@"\(", StringComparison.Ordinal) ? @"\("
                : text[index] == '$' ? "$" : null;
            if (delimiter is null) continue;
            var closing = delimiter == @"\[" ? @"\]" : delimiter == @"\(" ? @"\)" : delimiter;
            var bodyStart = index + delimiter.Length;
            var end = text.IndexOf(closing, bodyStart, StringComparison.Ordinal);
            while (end >= 0 && IsEscaped(text, end))
                end = text.IndexOf(closing, end + closing.Length, StringComparison.Ordinal);
            if (end < 0)
            {
                // 未闭合的公式可能仍在流式生成，不能消费掉半个 $$ 分隔符。
                index += delimiter.Length - 1;
                continue;
            }
            var content = text[bodyStart..end];
            if (string.IsNullOrWhiteSpace(content) ||
                delimiter == "$" && (char.IsWhiteSpace(content[0]) ||
                    char.IsWhiteSpace(content[^1]) || content.Contains('\n')) &&
                    !LooksLikeSpacedMath(content) ||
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
