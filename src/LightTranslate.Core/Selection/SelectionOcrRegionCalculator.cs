using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

public static class SelectionOcrRegionCalculator
{
    private const double HorizontalPadding = 6;
    private const double VerticalPadding = 24;

    public static ScreenRect Create(
        ScreenPoint pressPoint,
        ScreenPoint releasePoint)
    {
        var left = Math.Min(pressPoint.X, releasePoint.X) -
                   HorizontalPadding;
        var top = Math.Min(pressPoint.Y, releasePoint.Y) -
                  VerticalPadding;
        var right = Math.Max(pressPoint.X, releasePoint.X) +
                    HorizontalPadding;
        var bottom = Math.Max(pressPoint.Y, releasePoint.Y) +
                     VerticalPadding;
        return new ScreenRect(
            left,
            top,
            right - left,
            bottom - top);
    }

    public static ScreenRect? Intersect(
        ScreenRect region,
        ScreenRect bounds)
    {
        var left = Math.Max(region.Left, bounds.Left);
        var top = Math.Max(region.Top, bounds.Top);
        var right = Math.Min(region.Right, bounds.Right);
        var bottom = Math.Min(region.Bottom, bounds.Bottom);
        return right - left >= 5 && bottom - top >= 5
            ? new ScreenRect(
                left,
                top,
                right - left,
                bottom - top)
            : null;
    }
}
