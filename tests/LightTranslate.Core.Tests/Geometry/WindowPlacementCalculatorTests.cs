using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Geometry;

public sealed class WindowPlacementCalculatorTests
{
    [Fact]
    public void PlaceNearAnchor_UsesPreferredBottomRightPositionWhenItFits()
    {
        var result = WindowPlacementCalculator.PlaceNearAnchor(
            new ScreenPoint(100, 200),
            new ScreenSize(420, 360),
            new ScreenRect(0, 0, 1920, 1040));

        Assert.Equal(new ScreenPoint(108, 208), result);
    }

    [Fact]
    public void PlaceNearAnchor_ClampsWindowToWorkArea()
    {
        var result = WindowPlacementCalculator.PlaceNearAnchor(
            new ScreenPoint(1850, 1000),
            new ScreenSize(420, 360),
            new ScreenRect(0, 0, 1920, 1040));

        Assert.Equal(new ScreenPoint(1500, 680), result);
    }

    [Fact]
    public void PlaceNearAnchor_SupportsNegativeMonitorCoordinates()
    {
        var result = WindowPlacementCalculator.PlaceNearAnchor(
            new ScreenPoint(-100, 1000),
            new ScreenSize(420, 360),
            new ScreenRect(-1920, 0, 1920, 1040));

        Assert.Equal(new ScreenPoint(-420, 680), result);
    }
}

