using LightTranslate.Core.Text;

namespace LightTranslate.Core.Translation;

public sealed record TranslationResult(
    TranslationMode Mode,
    string Text,
    WordDefinition? Word)
{
    public bool MathNeedsReview { get; init; }

    public static TranslationResult Paragraph(string text, bool mathNeedsReview = false) =>
        new(TranslationMode.Paragraph, text, null) { MathNeedsReview = mathNeedsReview };

    public static TranslationResult Dictionary(WordDefinition word) =>
        new(TranslationMode.Word, string.Empty, word);
}
