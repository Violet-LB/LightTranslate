using LightTranslate.Core.Text;

namespace LightTranslate.Core.Translation;

public sealed record TranslationResult(
    TranslationMode Mode,
    string Text,
    WordDefinition? Word)
{
    public static TranslationResult Paragraph(string text) =>
        new(TranslationMode.Paragraph, text, null);

    public static TranslationResult Dictionary(WordDefinition word) =>
        new(TranslationMode.Word, string.Empty, word);
}
