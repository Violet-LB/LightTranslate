using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

/// <summary>位置在物理像素上计算，先避开手指与选区，再比较距离。</summary>
public static class SelectionPosition
{
    public static ScreenPoint Find(ScreenPoint anchor, ScreenSize size, ScreenRect work,
        ScreenRect? selection, double gap)
    {
        var fallback = WindowPlacementCalculator.PlaceNearAnchor(anchor, size, work, gap);
        var region = selection is { IsEmpty: false } rect && rect.IntersectsWith(work) &&
            rect.Inflate(40).Contains(new ScreenRect(anchor.X, anchor.Y, 1, 1)) ? rect
            : new ScreenRect(anchor.X - 5, anchor.Y - 10, 10, 20);
        var xs = new[] { fallback.X, anchor.X - size.Width - gap, region.Right + gap, region.Left - gap - size.Width };
        var ys = new[] { region.Bottom + gap, region.Top - size.Height - gap, anchor.Y + gap, anchor.Y - gap - size.Height };
        var maxX = Math.Max(work.Left, work.Right - size.Width);
        var maxY = Math.Max(work.Top, work.Bottom - size.Height);
        var best = fallback;
        var bestCost = double.PositiveInfinity;
        foreach (var y in ys)
        foreach (var x in xs)
        {
            var candidate = new ScreenRect(Math.Clamp(x, work.Left, maxX), Math.Clamp(y, work.Top, maxY), size.Width, size.Height);
            var distanceX = Math.Max(0, Math.Max(candidate.Left - anchor.X, anchor.X - candidate.Right));
            var distanceY = Math.Max(0, Math.Max(candidate.Top - anchor.Y, anchor.Y - candidate.Bottom));
            var cost = distanceX + distanceY + (candidate.Left < anchor.X ? 5 : 0) +
                (candidate.Top < anchor.Y ? 12 : 0) + (candidate.IntersectsWith(region.Inflate(2)) ? 5000 : 0) +
                (distanceX <= 3 && distanceY <= 3 ? 10000 : 0);
            if (cost >= bestCost) continue;
            bestCost = cost;
            best = new ScreenPoint(candidate.X, candidate.Y);
        }
        return best;
    }
}
