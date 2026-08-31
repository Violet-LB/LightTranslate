namespace LightTranslate.Core.Ocr;

public sealed class OcrException : Exception
{
    public OcrException(
        OcrFailureKind kind,
        string userMessage,
        Exception? innerException = null)
        : base(userMessage, innerException)
    {
        Kind = kind;
        UserMessage = userMessage;
    }

    public OcrFailureKind Kind { get; }

    public string UserMessage { get; }
}
