namespace LightTranslate.Core.Text;

public static class SelectionTextPolicy
{
    public const int MaximumTranslationLength = 8_000;

    public static SelectionEvaluation Evaluate(string? candidate)
    {
        var text = candidate?.Trim() ?? string.Empty;

        if (text.Length == 0)
        {
            return Reject(text, SelectionRejectionReason.Empty);
        }

        var meaningfulCharacterCount = 0;
        var containsEnglishLetter = false;

        foreach (var character in text)
        {
            if (char.IsLetterOrDigit(character))
            {
                meaningfulCharacterCount++;
            }

            if (IsEnglishLetter(character))
            {
                containsEnglishLetter = true;
            }
        }

        if (meaningfulCharacterCount < 2)
        {
            return Reject(text, SelectionRejectionReason.TooShort);
        }

        if (!containsEnglishLetter)
        {
            return Reject(text, SelectionRejectionReason.MissingEnglishLetter);
        }

        return new SelectionEvaluation(
            text,
            ShouldOfferTranslation: true,
            ExceedsTranslationLimit: text.Length > MaximumTranslationLength,
            SelectionRejectionReason.None);
    }

    private static SelectionEvaluation Reject(string text, SelectionRejectionReason reason) =>
        new(text, ShouldOfferTranslation: false, ExceedsTranslationLimit: false, reason);

    private static bool IsEnglishLetter(char character) =>
        character is >= 'A' and <= 'Z' or >= 'a' and <= 'z';
}

