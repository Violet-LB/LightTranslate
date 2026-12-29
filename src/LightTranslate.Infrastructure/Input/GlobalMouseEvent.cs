using LightTranslate.Core.Geometry;

namespace LightTranslate.Infrastructure.Input;

public enum GlobalMouseEventKind
{
    LeftButtonDown,
    LeftButtonUp
}

public sealed record GlobalMouseEvent(
    GlobalMouseEventKind Kind,
    ScreenPoint Position,
    ScreenPoint PressPosition,
    bool WasDragGesture,
    long TimestampMilliseconds,
    bool IsCurrentProcessInteraction);
