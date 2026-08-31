namespace LightTranslate.Core.Vocabulary;

public sealed record VocabularyEntry(
    Guid Id,
    string Term,
    string Meaning,
    string PartOfSpeech,
    string Pronunciation,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
