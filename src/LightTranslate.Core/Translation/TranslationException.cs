namespace LightTranslate.Core.Translation;

public sealed class TranslationException : Exception
{
    public TranslationException(
        TranslationFailureKind kind,
        string userMessage,
        Exception? innerException = null)
        : base(userMessage, innerException)
    {
        Kind = kind;
        UserMessage = userMessage;
    }

    public TranslationFailureKind Kind { get; }

    public string UserMessage { get; }
}
