using System.Text;
using System.Text.RegularExpressions;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Selection;

public enum SelectionPresentation { Toolbar, Icon, ShortcutOnly }

/// <summary>保留选中文字和用于翻译的文本两份值。清理规则仅作用于本次选择。</summary>
public sealed record QuickSelection(
    string Original, string Text, TranslationDirection Direction, TranslationMode Mode)
{
    public bool IsChinese => Direction == TranslationDirection.ChineseToEnglish;
    public bool TooLong => Text.Length > SelectionTextPolicy.MaximumTranslationLength;
    public bool WasCleaned => Original != Text;
    public string ActionName => TooLong ? "分段读" : IsChinese ? "译英文" :
        Mode == TranslationMode.Word ? "查词" : "翻译";

    private static readonly Regex Sensitive = new(
        @"(?i)(?:(?:\b(?:api[_ -]?key|authorization|password|access[_-]?token|client[_-]?secret)|密码|密钥)\s*[""']?\s*[:：=]|\bbearer\s+[a-z0-9_.-]{10,}|\b(?:sk-|gh[pousr]_|github_pat_)[a-z0-9_-]{15,}|-----BEGIN [A-Z ]*PRIVATE KEY-----|\beyJ[a-z0-9_-]{5,}\.[a-z0-9_-]{8,}\.[a-z0-9_-]{6,})",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex ListStart = new(
        @"^(?:[-*+•▪>]|[A-Za-z0-9]{1,3}[.)]|\[\d{1,4}\])\s|^#{1,6} ",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // 只修复有把握的跨行断词，其余复合词继续带连字符。
    private static readonly Regex BrokenSuffix = new(
        @"^(?:tions?|sions?|ments?|ness|ance|tive|able|ability|ing|ity|ally|ically|ence|mation|tional|ization|lated|mental|tionally|tionalized|tionality|dence|racy|ture|ent|ality|parison|ference|formance|rithm|cient|ly|lity|vity|tation|tionist|tially|ledge|proach|tures|producibility|sults|cision|vious|tients?|cation|cations|tational|sification|mance|uation|pression|rences|niques)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> HyphenPrefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "non", "pre", "post", "semi", "self", "cross", "multi", "anti", "co", "re", "long", "short",
        "high", "low", "full", "zero", "few", "end", "state", "of", "the", "real", "well", "fine",
        "patient", "image", "model", "data", "in", "out", "double", "time", "domain", "large", "small"
    };

    public static bool IsSensitive(string value) => Sensitive.IsMatch(value);

    public static QuickSelection? Prepare(string? source, bool allowChinese = true, bool clean = true)
    {
        if (string.IsNullOrWhiteSpace(source)) return null;
        var raw = source.Trim();
        if (raw.Length > 160_000 || IsSensitive(raw)) return null;
        var text = clean ? CleanText(raw) : raw;
        if (text.Length == 0 || IsSensitive(text)) return null;
        if (SelectionGloss.IsSymbol(text))
            return new(raw, text, TranslationDirection.EnglishToChinese, TranslationMode.Word);
        var han = text.Count(c => c is >= '\u3400' and <= '\u9fff');
        var latin = text.Count(char.IsAsciiLetter);
        var chinese = han >= 2 && han * 4 >= latin;
        if (chinese && !allowChinese) return null;
        if (!chinese && !SelectionTextPolicy.Evaluate(text).ShouldOfferTranslation) return null;
        if (chinese)
            return new(raw, text, TranslationDirection.ChineseToEnglish, TranslationMode.Paragraph);
        var word = text.Trim('“', '”', '"', '‘', '’', '\'', '(', ')', '[', ']', ',', '.', ';', ':', '!', '?', '，', '。');
        if (word.Length >= 2 && word.Length <= 90 &&
            TranslationModeDetector.Detect(word) == TranslationMode.Word)
            return new(raw, word, TranslationDirection.EnglishToChinese, TranslationMode.Word);
        return new(raw, text, TranslationDirection.EnglishToChinese, TranslationMode.Paragraph);
    }

    public static string CleanText(string original)
    {
        var text = original.Trim().ReplaceLineEndings("\n");
        if (text.Contains("~~~", StringComparison.Ordinal) || text.Contains("```", StringComparison.Ordinal) ||
            text.Contains(@"\begin{", StringComparison.Ordinal)) return text;
        text = text.Replace("\u00ad\n", "", StringComparison.Ordinal)
            .Replace("\u00ad", "", StringComparison.Ordinal).Replace("\u200b", "", StringComparison.Ordinal)
            .Replace("\ufeff", "", StringComparison.Ordinal).Replace('\u00a0', ' ')
            .Replace("ﬁ", "fi", StringComparison.Ordinal).Replace("ﬂ", "fl", StringComparison.Ordinal)
            .Replace("ﬀ", "ff", StringComparison.Ordinal);
        if (!text.Contains('\n')) return text;
        var lines = text.Split('\n');
        var result = new StringBuilder(text.Length);
        var inDisplayMath = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd();
            var prev = i > 0 ? lines[i - 1].TrimEnd() : "";
            var join = i > 0 && !inDisplayMath && IsContinuation(prev, line);
            if (join)
            {
                if (prev.EndsWith('-') && char.IsAsciiLetterLower(line[0]))
                {
                    var from = prev.Length - 1;
                    while (from > 0 && char.IsAsciiLetter(prev[from - 1])) from--;
                    var prefix = prev[from..^1];
                    if (prefix.Length > 1 && !HyphenPrefixes.Contains(prefix) &&
                        BrokenSuffix.Match(line) is { Success: true, Index: 0 }) result.Length--;
                }
                else if (!IsHan(prev[^1]) || !IsHan(line[0])) result.Append(' ');
            }
            else if (i > 0) result.Append('\n');
            result.Append(line);
            if (line.Trim() == "$$") inDisplayMath = !inDisplayMath;
            if (line.Contains(@"\[", StringComparison.Ordinal)) inDisplayMath = true;
            if (line.Contains(@"\]", StringComparison.Ordinal)) inDisplayMath = false;
        }
        return result.ToString().Trim();
    }

    private static bool IsContinuation(string prev, string line)
    {
        if (prev.Length < 2 || string.IsNullOrWhiteSpace(line) || char.IsWhiteSpace(line[0]) ||
            ListStart.IsMatch(line) || prev.StartsWith('#') ||
            prev.IndexOfAny(['|','\t','{','}','\\','$',';','=']) >= 0 ||
            line.IndexOfAny(['|','\t','{','}','\\','$','=']) >= 0) return false;
        if (prev.EndsWith('-')) return char.IsAsciiLetter(prev[^2]) && char.IsAsciiLetterLower(line[0]);
        if (prev[^1] is '.' or '?' or '!' or ':' or '。' or '？' or '！' or '：') return false;
        return (prev.Length >= 10 && char.IsAsciiLetterLower(line[0])) ||
            (prev.Length >= 18 && (char.IsDigit(line[0]) || IsHan(prev[^1]) && IsHan(line[0])));
    }

    private static bool IsHan(char c) => c is >= '\u3400' and <= '\u9fff';
}
