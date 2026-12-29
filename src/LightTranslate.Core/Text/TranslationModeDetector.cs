using System.Text.RegularExpressions;

namespace LightTranslate.Core.Text;

public static partial class TranslationModeDetector
{
    public static TranslationMode Detect(string text) =>
        SingleEnglishWordPattern().IsMatch(text.Trim())
            ? TranslationMode.Word
            : TranslationMode.Paragraph;

    [GeneratedRegex(@"^[A-Za-z]+(?:['’\-][A-Za-z]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex SingleEnglishWordPattern();
}

