using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.Core.Tests.Selection;

public sealed class SelectionGestureTrackerTests
{
    private readonly SelectionGestureTracker _tracker =
        new(500, 4, 4);

    [Fact]
    public void ShouldCapture_DragGesture_CapturesImmediately()
    {
        var result = _tracker.ShouldCapture(
            wasDragGesture: true,
            new ScreenPoint(120, 240),
            timestampMilliseconds: 1000,
            surfaceId: 10);

        Assert.True(result);
    }

    [Fact]
    public void ShouldCapture_SingleClick_DoesNotCapture()
    {
        var result = _tracker.ShouldCapture(
            wasDragGesture: false,
            new ScreenPoint(120, 240),
            timestampMilliseconds: 1000,
            surfaceId: 10);

        Assert.False(result);
    }

    [Fact]
    public void ShouldCapture_SecondNearbyClick_Captures()
    {
        _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1000,
            10);

        var result = _tracker.ShouldCapture(
            false,
            new ScreenPoint(122, 238),
            1300,
            10);

        Assert.True(result);
    }

    [Fact]
    public void ShouldCapture_SecondLateClick_DoesNotCapture()
    {
        _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1000,
            10);

        var result = _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1501,
            10);

        Assert.False(result);
    }

    [Fact]
    public void ShouldCapture_SecondDistantClick_DoesNotCapture()
    {
        _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1000,
            10);

        var result = _tracker.ShouldCapture(
            false,
            new ScreenPoint(130, 240),
            1200,
            10);

        Assert.False(result);
    }

    [Fact]
    public void ShouldCapture_ClickOnAnotherSurface_DoesNotCapture()
    {
        _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1000,
            10);

        var result = _tracker.ShouldCapture(
            false,
            new ScreenPoint(120, 240),
            1200,
            11);

        Assert.False(result);
    }
}
