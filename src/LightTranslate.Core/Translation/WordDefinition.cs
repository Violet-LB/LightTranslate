namespace LightTranslate.Core.Translation;

public sealed record WordDefinition(
    string Word,
    string Phonetic,
    IReadOnlyList<WordSense> Senses);
