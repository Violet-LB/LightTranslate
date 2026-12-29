using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Vocabulary;

public sealed record VocabularyEntryDraft(
    string Term,
    string Meaning,
    string PartOfSpeech,
    string Pronunciation)
{
    public static VocabularyEntryDraft FromWord(
        string selectedText,
        WordDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var meanings = definition.Senses
            .SelectMany(sense => sense.Meanings)
            .Where(meaning => !string.IsNullOrWhiteSpace(meaning))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var partsOfSpeech = definition.Senses
            .Select(sense => sense.PartOfSpeech?.Trim())
            .Where(part => !string.IsNullOrWhiteSpace(part))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return new VocabularyEntryDraft(
            string.IsNullOrWhiteSpace(selectedText)
                ? definition.Word
                : selectedText,
            string.Join("；", meanings),
            string.Join(" / ", partsOfSpeech),
            definition.Phonetic);
    }

    public static VocabularyEntryDraft? TryFromPhrase(
        string selectedText,
        string translation)
    {
        var normalizedTerm = NormalizeWhitespace(selectedText);
        if (string.IsNullOrWhiteSpace(normalizedTerm) ||
            normalizedTerm.Length > 160 ||
            normalizedTerm.Split(
                ' ',
                StringSplitOptions.RemoveEmptyEntries).Length > 12)
        {
            return null;
        }

        return new VocabularyEntryDraft(
            normalizedTerm,
            translation,
            "短语",
            string.Empty);
    }

    private static string NormalizeWhitespace(string value) =>
        string.Join(
            " ",
            (value ?? string.Empty).Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries));
}
