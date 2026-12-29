using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

public sealed record SelectionReadResult(
    bool IsSuccess,
    string Text,
    ScreenRect? Bounds,
    SelectionCaptureMethod Method,
    string? FailureReason)
{
    public bool IsProtected { get; init; }

    public static SelectionReadResult Protected() =>
        Failure("受保护的输入区域，已停止读取。") with { IsProtected = true };

    public static SelectionReadResult Success(
        string text,
        ScreenRect? bounds,
        SelectionCaptureMethod method) =>
        new(true, text, bounds, method, null);

    public static SelectionReadResult Failure(string reason) =>
        new(false, string.Empty, null, SelectionCaptureMethod.None, reason);
}

