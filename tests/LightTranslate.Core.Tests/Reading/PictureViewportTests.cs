using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;

namespace LightTranslate.Core.Tests.Reading;

public sealed class PictureViewportTests
{
    [Theory]
    [InlineData(2200, 760)]
    [InlineData(180, 2600)]
    [InlineData(50, 45)]
    public void FitAndResetHaveNoClipping(int width, int height)
    {
        var view = PictureViewport.Fit(new(width, height), new(810, 570));
        var bounds = view.Bounds;
        Assert.True(new ScreenRect(0, 0, 810, 570).Contains(bounds));
        Assert.Equal(405, bounds.CenterX, 6);
        Assert.Equal(285, bounds.CenterY, 6);
        Assert.Equal((double)width / height, bounds.Width / bounds.Height, 6);
        var altered = view.ZoomAt(new(75, 81), 99).Pan(100, -900);
        Assert.Equal(16, altered.Zoom);
        Assert.Equal(view, altered.ZoomAt(new(28, 40), .01));
    }

    [Fact]
    public void ZoomKeepsTheSameDetailUnderTheCursor()
    {
        var start = PictureViewport.Fit(new(2048, 1536), new(640, 480));
        var cursor = new ScreenPoint(425, 181);
        var bounds = start.ZoomAt(cursor, 2.4).Bounds;
        Assert.Equal(cursor.X / 640, (cursor.X - bounds.Left) / bounds.Width, 6);
        Assert.Equal(cursor.Y / 480, (cursor.Y - bounds.Top) / bounds.Height, 6);
    }

    [Fact]
    public void SwappingTheThumbnailForTheFullImageKeepsTheZoomAndCenter()
    {
        var before = PictureViewport.Fit(new(512, 256), new(860, 600)).ZoomAt(new(440, 265), 3).Pan(120, 40);
        var after = before.ReplaceImage(new(2048, 1024));
        Assert.Equal(2048, after.Image.Width);
        Assert.Equal(before.Zoom, after.Zoom);
        Assert.Equal(before.Bounds.Left, after.Bounds.Left, 6);
        Assert.Equal(before.Bounds.Top, after.Bounds.Top, 6);
        Assert.Equal(before.Bounds.Width, after.Bounds.Width, 6);
    }

    [Fact]
    public void ResizingKeepsTheDetailAndHugeDragsStopAtThePictureEdges()
    {
        var start = PictureViewport.Fit(new(1500, 1500), new(700, 700));
        var moved = start.ZoomAt(new(350, 350), 3).Pan(-210, 210);
        var resized = moved.Resize(new(400, 600));
        Assert.Equal(.6, (200 - resized.Bounds.Left) / resized.Bounds.Width, 6);
        Assert.Equal(.4, (300 - resized.Bounds.Top) / resized.Bounds.Height, 6);
        var limit = resized.Pan(10000, -10000);
        Assert.Equal(0, limit.Bounds.Left);
        Assert.Equal(600, limit.Bounds.Bottom);
        Assert.True(PictureViewport.Fit(default, default).Bounds.IsEmpty);
    }
}
