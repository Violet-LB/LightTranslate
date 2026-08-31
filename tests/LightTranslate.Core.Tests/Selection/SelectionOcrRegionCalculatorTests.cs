using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.Core.Tests.Selection;

public sealed class SelectionOcrRegionCalculatorTests
{
    [Fact]
    public void Create_ExpandsHorizontalDragIntoReadableTextBand()
    {
        var region = SelectionOcrRegionCalculator.Create(
            new ScreenPoint(120, 300),
            new ScreenPoint(420, 302));

        Assert.Equal(new ScreenRect(114, 276, 312, 50), region);
    }

    [Fact]
    public void Create_NormalizesReverseDrag()
    {
        var forward = SelectionOcrRegionCalculator.Create(
            new ScreenPoint(100, 200),
            new ScreenPoint(300, 260));
        var reverse = SelectionOcrRegionCalculator.Create(
            new ScreenPoint(300, 260),
            new ScreenPoint(100, 200));

        Assert.Equal(forward, reverse);
    }

    [Fact]
    public void Intersect_ClipsRegionToVirtualScreen()
    {
        var clipped = SelectionOcrRegionCalculator.Intersect(
            new ScreenRect(-20, -10, 100, 80),
            new ScreenRect(0, 0, 1920, 1080));

        Assert.Equal(new ScreenRect(0, 0, 80, 70), clipped);
    }
}
