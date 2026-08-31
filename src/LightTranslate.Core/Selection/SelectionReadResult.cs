using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

public sealed record SelectionReadResult(
    bool IsSuccess,
    string Text,
    ScreenRect? Bounds,
    SelectionCaptureMethod Method,
    string? FailureReason)
{
    public static SelectionReadResult Success(
        string text,
        ScreenRect? bounds,
        SelectionCaptureMethod method) =>
        new(true, text, bounds, method, null);

    public static SelectionReadResult Failure(string reason) =>
        new(false, string.Empty, null, SelectionCaptureMethod.None, reason);
}

