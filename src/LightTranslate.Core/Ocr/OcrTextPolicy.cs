using System.Text.RegularExpressions;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Ocr;

public static partial class OcrTextPolicy
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var normalizedNewLines = text
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n');
        var lines = normalizedNewLines
            .Split('\n')
            .Select(CleanLine)
            .ToList();

        while (lines.Count > 0 && lines[0].Length == 0)
        {
            lines.RemoveAt(0);
        }

        while (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var result = new List<string>();
        var previousWasEmpty = false;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                if (!previousWasEmpty && result.Count > 0)
                {
                    result.Add(string.Empty);
                }

                previousWasEmpty = true;
                continue;
            }

            result.Add(line);
            previousWasEmpty = false;
        }

        return string.Join('\n', result).Trim();
    }

    public static bool ContainsValidEnglish(string? text) =>
        SelectionTextPolicy.Evaluate(Normalize(text))
            .ShouldOfferTranslation;

    private static string CleanLine(string line)
    {
        var cleaned = new string(
            line.Where(character =>
                    !char.IsControl(character) || character == '\t')
                .ToArray());
        return HorizontalWhitespacePattern()
            .Replace(cleaned, " ")
            .Trim();
    }

    [GeneratedRegex(@"[^\S\r\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalWhitespacePattern();
}
