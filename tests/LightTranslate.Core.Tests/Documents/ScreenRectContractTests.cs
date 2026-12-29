using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 文档策略依赖的 <see cref="ScreenRect"/> 契约：坐标原点在左上角（Top &lt; Bottom），
/// 所有几何判定都建立在下面这些语义上。
/// </summary>
public sealed class ScreenRectContractTests
{
    [Fact]
    public void FromBounds_RightToLeftOrBottomToTop_ClampsToZeroSize()
    {
        var rect = ScreenRect.FromBounds(100, 200, 40, 100);

        Assert.Equal(0, rect.Width);
        Assert.Equal(0, rect.Height);
        Assert.True(rect.IsEmpty);
    }

    [Fact]
    public void FromBounds_NormalCorners_KeepsTopLeftOriginOrder()
    {
        var rect = ScreenRect.FromBounds(10, 20, 60, 90);

        Assert.Equal(10, rect.Left);
        Assert.Equal(20, rect.Top);
        Assert.Equal(60, rect.Right);
        Assert.Equal(90, rect.Bottom);
        Assert.Equal(50, rect.Width);
        Assert.Equal(70, rect.Height);
        Assert.False(rect.IsEmpty);
    }

    [Fact]
    public void CenterAndArea_FollowTheTopLeftConvention()
    {
        var rect = ScreenRect.FromBounds(100, 200, 300, 260);

        Assert.Equal(200, rect.CenterX);
        Assert.Equal(230, rect.CenterY);
        Assert.Equal(200 * 60, rect.Area);
    }

    [Fact]
    public void Empty_IsEmptyAndHasZeroSize()
    {
        Assert.True(ScreenRect.Empty.IsEmpty);
        Assert.Equal(0, ScreenRect.Empty.Area);
    }

    [Fact]
    public void Union_CoversBothRectangles()
    {
        var union = ScreenRect.FromBounds(10, 20, 30, 40)
            .Union(ScreenRect.FromBounds(25, 15, 50, 30));

        Assert.Equal(ScreenRect.FromBounds(10, 15, 50, 40), union);
    }

    [Fact]
    public void Inflate_GrowsOnAllFourSides()
    {
        var inflated = ScreenRect.FromBounds(10, 20, 30, 40).Inflate(2);

        Assert.Equal(ScreenRect.FromBounds(8, 18, 32, 42), inflated);
    }

    [Fact]
    public void Inflate_OverLargeDelta_NeverGoesNegative()
    {
        var inflated = ScreenRect.FromBounds(10, 20, 12, 22).Inflate(-5);

        Assert.Equal(0, inflated.Width);
        Assert.Equal(0, inflated.Height);
    }

    [Fact]
    public void Contains_SmallerRectInside_IsTrue()
    {
        var outer = ScreenRect.FromBounds(10, 20, 300, 400);

        Assert.True(outer.Contains(ScreenRect.FromBounds(50, 60, 100, 120)));
    }

    [Fact]
    public void Contains_WithinDefaultTolerance_IsTrue()
    {
        // 默认容差 1.5 点：框线粗细造成的溢出不算"越界"。
        var outer = ScreenRect.FromBounds(10, 20, 300, 400);

        Assert.True(outer.Contains(ScreenRect.FromBounds(9, 19, 301, 401)));
    }

    [Fact]
    public void Contains_BeyondDefaultTolerance_IsFalse()
    {
        var outer = ScreenRect.FromBounds(10, 20, 300, 400);

        Assert.False(outer.Contains(ScreenRect.FromBounds(8, 19, 301, 401)));
    }

    [Fact]
    public void IntersectsWith_OverlappingRects_IsTrue()
    {
        Assert.True(ScreenRect.FromBounds(0, 0, 100, 100)
            .IntersectsWith(ScreenRect.FromBounds(50, 50, 150, 150)));
    }

    [Fact]
    public void IntersectsWith_EdgeTouchingRects_IsFalse()
    {
        // 只是相接（重叠面积为 0）不算相交：遮盖与保留区域的判定依赖这一点。
        Assert.False(ScreenRect.FromBounds(0, 0, 100, 100)
            .IntersectsWith(ScreenRect.FromBounds(100, 0, 200, 100)));
        Assert.False(ScreenRect.FromBounds(0, 0, 100, 100)
            .IntersectsWith(ScreenRect.FromBounds(0, 100, 100, 200)));
    }

    [Fact]
    public void OverlapRatio_UsesTheSmallerRectangleAsDenominator()
    {
        // 小矩形完全落在大矩形里：比例是 1，而不是"交集 ÷ 大矩形"。
        var ratio = ScreenRect.FromBounds(0, 0, 100, 100)
            .OverlapRatio(ScreenRect.FromBounds(10, 10, 20, 20));

        Assert.Equal(1.0, ratio, 6);
    }

    [Fact]
    public void OverlapRatio_HalfOverlap_IsHalf()
    {
        var ratio = ScreenRect.FromBounds(0, 0, 100, 100)
            .OverlapRatio(ScreenRect.FromBounds(50, 0, 200, 100));

        Assert.Equal(0.5, ratio, 6);
    }

    [Fact]
    public void OverlapRatio_Disjoint_IsZero()
    {
        Assert.Equal(
            0,
            ScreenRect.FromBounds(0, 0, 10, 10)
                .OverlapRatio(ScreenRect.FromBounds(20, 20, 30, 30)));
    }
}
