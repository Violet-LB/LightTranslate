using System.Text.RegularExpressions;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Translation;

public static class MathOutputQuality
{
    private static readonly Regex CodeOrLink = new(
        @"```[\s\S]*?```|~~~[\s\S]*?~~~|`[^`\r\n]*`|https?://\S+",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex MathSyntax = new(
        @"[α-ωΑ-Ωϑϕϵℓ∂∇∑∏∫√∞≤≥≠≈∈∉⊂⊆⊗⌊⌋⌈⌉²³¹⁰-⁹₀-₉]|" +
        @"\\(?:frac|dfrac|sqrt|sum|int|begin|alpha|beta|delta|theta|ell|left|mathbf)\b|" +
        @"\b[A-Za-z][A-Za-z0-9]*[_^](?:\{|[A-Za-z0-9])|\b[A-Za-z]\s*[=<>]\s*\S",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Fragment = new(
        @"^[\sA-Za-z0-9α-ωΑ-Ωℓ⌊⌋⌈⌉⎣⎦⎡⎤∑∫√∂_^{}()[\]/=+−–-]+$",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ReviewMarker = new(
        @"[\[［]需核对[^\]］]*[\]］]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex FlattenedFraction = new(
        @"[⌊⌈]\s*[A-Za-z]\s+[0-9]+\s*[⌋⌉]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex FlattenedSymbol = new(
        @"[α-ωΑ-Ω][A-Za-z0-9ℓ]",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ProseWord = new(
        @"[A-Za-z]{3,}", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public static bool SourceNeedsReview(string text) =>
        HasBrokenLayout(text) || MathTextParser.Parse(CodeOrLink.Replace(text, " "))
            .Any(part => part.Kind == MathTextKind.Text && FlattenedSymbol.IsMatch(part.Content));

    public static bool HasReviewMarker(string text) =>
        ReviewMarker.IsMatch(text) || text.Contains("无法辨认", StringComparison.Ordinal);

    public static bool HasUnformattedMath(string text) =>
        MathTextParser.Parse(CodeOrLink.Replace(text, " "))
            .Any(part => part.Kind == MathTextKind.Text && MathSyntax.IsMatch(part.Content));

    public static bool HasFormattedMath(string text) =>
        MathTextParser.Parse(CodeOrLink.Replace(text, " "))
            .Any(part => part.Kind != MathTextKind.Text);

    public static bool HasBrokenLayout(string text)
    {
        foreach (var part in MathTextParser.Parse(CodeOrLink.Replace(text, " ")))
        {
            if (part.Kind != MathTextKind.Text) continue;
            if (FlattenedFraction.IsMatch(part.Content)) return true;
            var consecutive = 0;
            foreach (var line in part.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            {
                var trimmed = line.Trim();
                // PDF 复制常把分子、分母和括号各排一行；正常段落和编号列表不能命中。
                if (trimmed.Length == 0) continue;
                consecutive = trimmed.Length <= 16 && Fragment.IsMatch(trimmed)
                    ? consecutive + 1 : 0;
                if (consecutive >= 3) return true;
            }
        }
        return false;
    }

    public static bool NeedsRepair(string source, string translation) =>
        HasUnformattedMath(translation) || HasBrokenLayout(translation) || HasMalformedMath(translation) ||
        (HasFormattedMath(source) || HasUnformattedMath(source)) &&
        !HasFormattedMath(translation) && !HasReviewMarker(translation);

    public static bool HasMalformedMath(string text)
    {
        foreach (var part in MathTextParser.Parse(CodeOrLink.Replace(text, " ")))
        {
            if (part.Kind == MathTextKind.Text) continue;
            var depth = 0;
            for (var index = 0; index < part.Content.Length; index++)
            {
                var character = part.Content[index];
                if (character == '\\')
                {
                    index++;
                    continue;
                }
                if (character == '{') depth++;
                if (character == '}' && --depth < 0) return true;
                if (character is '^' or '_')
                {
                    var next = index + 1;
                    while (next < part.Content.Length && char.IsWhiteSpace(part.Content[next])) next++;
                    if (next == part.Content.Length || part.Content[next] is '"' or '^' or '_' or '}') return true;
                }
            }
            if (depth != 0) return true;
        }
        return false;
    }

    // 自动排版不得把整段译文换成仅有公式的回答，也不接受重译/摘要。
    public static bool PreservesProse(string before, string after)
    {
        static string ChineseProse(string value) => string.Concat(
            MathTextParser.Parse(ReviewMarker.Replace(value, ""))
                .Where(part => part.Kind == MathTextKind.Text)
                .SelectMany(part => part.Content)
                .Where(character => character is >= '\u3400' and <= '\u9fff'));
        var prose = ChineseProse(before);
        var chinesePreserved = prose.Length == 0
            ? !string.IsNullOrWhiteSpace(after) && after.Length >= before.Length / 2
            : prose == ChineseProse(after);
        return chinesePreserved && MathTextParser.Parse(before)
            .Where(part => part.Kind == MathTextKind.Text)
            .SelectMany(part => ProseWord.Matches(part.Content).Cast<Match>())
            .All(word => after.Contains(word.Value, StringComparison.Ordinal));
    }
}
