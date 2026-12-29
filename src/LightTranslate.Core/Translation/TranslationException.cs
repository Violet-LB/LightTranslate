namespace LightTranslate.Core.Translation;

public sealed class TranslationException : Exception
{
    public TranslationException(
        TranslationFailureKind kind,
        string userMessage,
        Exception? innerException = null,
        string? partialText = null)
        : base(userMessage, innerException)
    {
        Kind = kind;
        UserMessage = userMessage;
        PartialText = partialText;
    }

    public TranslationFailureKind Kind { get; }

    public string UserMessage { get; }

    public string? PartialText { get; }
}
