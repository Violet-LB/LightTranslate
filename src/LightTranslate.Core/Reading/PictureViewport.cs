using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Reading;

/// <summary>图文笔记的局部视口。缩放以适窗尺寸为基准，与阅读器的页码和缩放相互独立。</summary>
public readonly record struct PictureViewport
{
    public ScreenSize Image { get; }
    public ScreenSize Stage { get; }
    public ScreenRect Bounds { get; }
    public double Zoom { get; }

    private PictureViewport(ScreenSize image, ScreenSize stage, double zoom, ScreenPoint source, ScreenPoint target)
    {
        if (image.Width <= 0 || image.Height <= 0 || stage.Width <= 0 || stage.Height <= 0) return;
        Image = image;
        Stage = stage;
        Zoom = Math.Clamp(zoom, 1, 16);
        var scale = Math.Min(3, Math.Min(stage.Width / image.Width, stage.Height / image.Height)) * Zoom;
        var width = image.Width * scale;
        var height = image.Height * scale;
        static double Align(double offset, double length, double limit) =>
            length <= limit ? (limit - length) / 2 : Math.Clamp(offset, limit - length, 0);
        Bounds = new(Align(target.X - source.X * width, width, stage.Width),
            Align(target.Y - source.Y * height, height, stage.Height), width, height);
    }

    public static PictureViewport Fit(ScreenSize image, ScreenSize stage) =>
        new(image, stage, 1, new(.5, .5), new(stage.Width / 2, stage.Height / 2));

    private ScreenPoint Relative(ScreenPoint point) => Bounds.IsEmpty ? new(.5, .5) :
        new(Math.Clamp((point.X - Bounds.Left) / Bounds.Width, 0, 1),
            Math.Clamp((point.Y - Bounds.Top) / Bounds.Height, 0, 1));

    public PictureViewport ZoomAt(ScreenPoint point, double factor) =>
        new(Image, Stage, Zoom * factor, Relative(point), point);

    public PictureViewport Pan(double dx, double dy) =>
        new(Image, Stage, Zoom, default, new(Bounds.Left + dx, Bounds.Top + dy));

    public PictureViewport ReplaceImage(ScreenSize image) =>
        new(image, Stage, Zoom, Relative(new(Stage.Width / 2, Stage.Height / 2)), new(Stage.Width / 2, Stage.Height / 2));

    public PictureViewport Resize(ScreenSize stage) =>
        new(Image, stage, Zoom, Relative(new(Stage.Width / 2, Stage.Height / 2)), new(stage.Width / 2, stage.Height / 2));
}
