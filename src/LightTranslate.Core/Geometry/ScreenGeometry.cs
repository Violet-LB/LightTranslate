namespace LightTranslate.Core.Geometry;

public readonly record struct ScreenPoint(double X, double Y);

public readonly record struct ScreenSize(double Width, double Height);

public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double Left => X;

    public double Top => Y;

    public double Right => X + Width;

    public double Bottom => Y + Height;

    public double CenterX => X + (Width / 2);

    public double CenterY => Y + (Height / 2);

    public double Area => Width * Height;

    /// <summary>
    /// 由左右上下边界构造。负的宽高收敛为 0，避免调用方手工做 Max(0, …)。
    /// </summary>
    public static ScreenRect FromBounds(
        double left,
        double top,
        double right,
        double bottom) =>
        new(
            left,
            top,
            Math.Max(0, right - left),
            Math.Max(0, bottom - top));

    public static ScreenRect Empty => new(0, 0, 0, 0);

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public ScreenRect Union(ScreenRect other) =>
        FromBounds(
            Math.Min(Left, other.Left),
            Math.Min(Top, other.Top),
            Math.Max(Right, other.Right),
            Math.Max(Bottom, other.Bottom));

    public ScreenRect Inflate(double delta) =>
        new(
            X - delta,
            Y - delta,
            Math.Max(0, Width + (delta * 2)),
            Math.Max(0, Height + (delta * 2)));

    public bool Contains(ScreenRect inner, double tolerance = 1.5) =>
        inner.Left >= Left - tolerance &&
        inner.Right <= Right + tolerance &&
        inner.Top >= Top - tolerance &&
        inner.Bottom <= Bottom + tolerance;

    public bool IntersectsWith(ScreenRect other) =>
        Left < other.Right && other.Left < Right &&
        Top < other.Bottom && other.Top < Bottom;

    /// <summary>交集面积 ÷ 两个矩形中较小者的面积。</summary>
    public double OverlapRatio(ScreenRect other)
    {
        var width = Math.Min(Right, other.Right) - Math.Max(Left, other.Left);
        var height = Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top);
        if (width <= 0 || height <= 0)
        {
            return 0;
        }

        var shorter = Math.Min(Area, other.Area);
        return shorter <= 0 ? 0 : (width * height) / shorter;
    }
}

