using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Selection;

/// <summary>位置在物理像素上计算，先避开手指与选区，再比较距离。</summary>
public static class SelectionPosition
{
    public static ScreenPoint Find(ScreenPoint anchor, ScreenSize size, ScreenRect work,
        ScreenRect? selection, double gap, double? actionOffset = null)
    {
        var fallback = WindowPlacementCalculator.PlaceNearAnchor(anchor, size, work, gap);
        var scale = Math.Max(.5, gap / WindowPlacementCalculator.DefaultGap);
        var region = selection is { IsEmpty: false } rect && rect.IntersectsWith(work) &&
            rect.Inflate(40 * scale).Contains(new ScreenRect(anchor.X, anchor.Y, 1, 1)) ? rect
            : new ScreenRect(anchor.X - 5 * scale, anchor.Y - 10 * scale, 10 * scale, 20 * scale);
        var maxX = Math.Max(work.Left, work.Right - size.Width);
        var maxY = Math.Max(work.Top, work.Bottom - size.Height);
        // 选区太大时，四个屏幕角也应参与比较。小浮条优先让主操作对准松手处。
        var target = Math.Clamp(actionOffset ?? 0, 0, size.Width);
        ReadOnlySpan<double> xs = [fallback.X, anchor.X - size.Width - gap, region.Right + gap,
            region.Left - gap - size.Width, anchor.X - target, work.Left, maxX];
        ReadOnlySpan<double> ys = [region.Bottom + gap, region.Top - size.Height - gap,
            anchor.Y + gap, anchor.Y - gap - size.Height, work.Top, maxY];
        var span = Math.Max(1, work.Width + work.Height);
        var best = fallback;
        var bestCost = double.PositiveInfinity;
        foreach (var y in ys)
            foreach (var x in xs)
            {
                var candidate = new ScreenRect(Math.Clamp(x, work.Left, maxX), Math.Clamp(y, work.Top, maxY), size.Width, size.Height);
                var dx = Math.Max(0, Math.Max(candidate.Left - anchor.X, anchor.X - candidate.Right));
                var dy = Math.Max(0, Math.Max(candidate.Top - anchor.Y, anchor.Y - candidate.Bottom));
                var coversPointer = dx <= 3 * scale && dy <= 3 * scale;
                var overlap = candidate.OverlapRatio(region);
                var horizontal = actionOffset != null ? Math.Abs(candidate.Left + target - anchor.X) :
                    dx + (candidate.Left < anchor.X ? 5 * scale : 0);
                var distance = horizontal + dy + (candidate.Top < anchor.Y ? 12 * scale : 0);
                if (overlap == 0 && candidate.IntersectsWith(region.Inflate(2 * scale))) distance += gap * 2;
                // 先让开鼠标，再让开选文。实在放不下时，短浮条侧重够得着，
                // 较大的译文卡片侧重少遮住原文。两种移动代价都低于任意一次遮挡。
                var movement = Math.Min(1, distance / span) * (actionOffset == null ? .4 : 1.25);
                var cost = (coversPointer ? 5 : 0) + (overlap > 0 ? 2 + overlap : 0) + movement;
                if (cost >= bestCost) continue;
                bestCost = cost;
                best = new ScreenPoint(candidate.X, candidate.Y);
            }
        return best;
    }
}
