namespace LightTranslate.Core.Translation;

public sealed record WordSense(
    string PartOfSpeech,
    IReadOnlyList<string> Meanings);
