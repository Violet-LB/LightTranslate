using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

public sealed class SelectionGestureTracker
{
    private readonly long _doubleClickWindowMilliseconds;
    private readonly double _maximumHorizontalDistance;
    private readonly double _maximumVerticalDistance;
    private ClickSample? _previousClick;

    public SelectionGestureTracker(
        long doubleClickWindowMilliseconds,
        double maximumHorizontalDistance,
        double maximumVerticalDistance)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            doubleClickWindowMilliseconds);
        ArgumentOutOfRangeException.ThrowIfNegative(
            maximumHorizontalDistance);
        ArgumentOutOfRangeException.ThrowIfNegative(
            maximumVerticalDistance);

        _doubleClickWindowMilliseconds = doubleClickWindowMilliseconds;
        _maximumHorizontalDistance = maximumHorizontalDistance;
        _maximumVerticalDistance = maximumVerticalDistance;
    }

    public bool ShouldCapture(
        bool wasDragGesture,
        ScreenPoint releasePoint,
        long timestampMilliseconds,
        long surfaceId)
    {
        if (wasDragGesture)
        {
            _previousClick = null;
            return true;
        }

        var current = new ClickSample(
            releasePoint,
            timestampMilliseconds,
            surfaceId);
        if (_previousClick is not { } previous)
        {
            _previousClick = current;
            return false;
        }

        var elapsed = timestampMilliseconds -
                      previous.TimestampMilliseconds;
        var isDoubleClick =
            elapsed >= 0 &&
            elapsed <= _doubleClickWindowMilliseconds &&
            surfaceId == previous.SurfaceId &&
            Math.Abs(releasePoint.X - previous.Position.X) <=
            _maximumHorizontalDistance &&
            Math.Abs(releasePoint.Y - previous.Position.Y) <=
            _maximumVerticalDistance;

        _previousClick = isDoubleClick ? null : current;
        return isDoubleClick;
    }

    public void Reset() => _previousClick = null;

    private readonly record struct ClickSample(
        ScreenPoint Position,
        long TimestampMilliseconds,
        long SurfaceId);
}
