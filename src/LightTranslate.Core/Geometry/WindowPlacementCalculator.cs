namespace LightTranslate.Core.Geometry;

public static class WindowPlacementCalculator
{
    public const double DefaultGap = 8;

    public static ScreenPoint PlaceNearAnchor(
        ScreenPoint anchor,
        ScreenSize window,
        ScreenRect workArea,
        double gap = DefaultGap)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(window.Width);
        ArgumentOutOfRangeException.ThrowIfNegative(window.Height);
        ArgumentOutOfRangeException.ThrowIfNegative(gap);

        var preferredX = anchor.X + gap;
        var preferredY = anchor.Y + gap;
        var maximumX = Math.Max(workArea.Left, workArea.Right - window.Width);
        var maximumY = Math.Max(workArea.Top, workArea.Bottom - window.Height);

        return new ScreenPoint(
            Math.Clamp(preferredX, workArea.Left, maximumX),
            Math.Clamp(preferredY, workArea.Top, maximumY));
    }
}

