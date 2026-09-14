using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Geometry;

public sealed class CardSizePolicyTests
{
    // 与 TranslationCardWindow.xaml 的 MinWidth/MaxWidth/MinHeight/MaxHeight 对齐。
    private static readonly CardSizeBounds Bounds = new(360, 1100, 300, 900);

    private static readonly ScreenSize WorkArea = new(1920, 1040);

    [Fact]
    public void Sanitize_Null_ReturnsNull() =>
        Assert.Null(CardSizePolicy.Sanitize(null));

    [Fact]
    public void Sanitize_WithinStorableRange_ReturnsSameSize()
    {
        var size = new ScreenSize(700, 600);

        Assert.Equal(size, CardSizePolicy.Sanitize(size));
    }

    [Theory]
    [InlineData(double.NaN, 600)]
    [InlineData(700, double.NaN)]
    [InlineData(double.PositiveInfinity, 600)]
    [InlineData(700, double.NegativeInfinity)]
    public void Sanitize_NonFinite_ReturnsNull(
        double width,
        double height) =>
        Assert.Null(CardSizePolicy.Sanitize(
            new ScreenSize(width, height)));

    [Theory]
    [InlineData(0, 600)]
    [InlineData(-1, 600)]
    [InlineData(99, 600)]
    [InlineData(700, 0)]
    [InlineData(700, 4001)]
    public void Sanitize_OutOfStorableRange_ReturnsNull(
        double width,
        double height) =>
        Assert.Null(CardSizePolicy.Sanitize(
            new ScreenSize(width, height)));

    [Fact]
    public void Sanitize_AtStorableBoundaries_KeepsSize()
    {
        Assert.NotNull(CardSizePolicy.Sanitize(
            new ScreenSize(100, 100)));
        Assert.NotNull(CardSizePolicy.Sanitize(
            new ScreenSize(4000, 4000)));
    }

    [Fact]
    public void Resolve_OptionOff_ReturnsNull()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: false,
            new ScreenSize(700, 600));

        Assert.Null(CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Fact]
    public void Resolve_NoRememberedSize_ReturnsNull()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            Size: null);

        Assert.Null(CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Theory]
    [InlineData(double.NaN, 600)]
    [InlineData(700, double.PositiveInfinity)]
    public void Resolve_NonFiniteRememberedSize_ReturnsNull(
        double width,
        double height)
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(width, height));

        Assert.Null(CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Fact]
    public void Resolve_NonFiniteWorkArea_ReturnsNull()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(700, 600));

        Assert.Null(CardSizePolicy.Resolve(
            remembered,
            Bounds,
            new ScreenSize(double.NaN, 1040)));
    }

    [Fact]
    public void Resolve_WithinBoundsAndWorkArea_ReturnsExactRememberedSize()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(700, 600));

        Assert.Equal(
            new ScreenSize(700, 600),
            CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Fact]
    public void Resolve_AboveMaximumWidth_ClampsToMaximumWidth()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(5000, 600));

        Assert.Equal(
            new ScreenSize(1100, 600),
            CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Fact]
    public void Resolve_BelowMinimumHeight_ClampsToMinimumHeight()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(700, 100));

        Assert.Equal(
            new ScreenSize(700, 300),
            CardSizePolicy.Resolve(remembered, Bounds, WorkArea));
    }

    [Fact]
    public void Resolve_TallerThanWorkArea_ShrinksToWorkAreaFraction()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(700, 900));

        // 800 × 0.9 = 720，低于卡片的 900 上限。
        Assert.Equal(
            new ScreenSize(700, 720),
            CardSizePolicy.Resolve(
                remembered,
                Bounds,
                new ScreenSize(1920, 800)));
    }

    [Fact]
    public void Resolve_WiderThanWorkArea_ShrinksToWorkAreaFraction()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(1100, 600));

        // 1000 × 0.9 = 900，低于卡片的 1100 上限。
        Assert.Equal(
            new ScreenSize(900, 600),
            CardSizePolicy.Resolve(
                remembered,
                Bounds,
                new ScreenSize(1000, 1040)));
    }

    [Fact]
    public void Resolve_WorkAreaSmallerThanMinimumHeight_NeverGoesBelowMinimumHeight()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(700, 600));

        // 200 × 0.9 = 180 比卡片下限还小，退回下限而不是算出一个更离谱的值。
        Assert.Equal(
            new ScreenSize(700, 300),
            CardSizePolicy.Resolve(
                remembered,
                Bounds,
                new ScreenSize(1920, 200)));
    }

    [Fact]
    public void Resolve_UnknownWorkArea_SkipsWorkAreaConstraint()
    {
        var remembered = new RememberedCardSize(
            IsEnabled: true,
            new ScreenSize(900, 800));

        // default(ScreenSize) 是窗口服务读不到显示器时的返回值。此时应当完全
        // 不施加工作区约束，而不是把尺寸一路压到卡片下限。
        Assert.Equal(
            new ScreenSize(900, 800),
            CardSizePolicy.Resolve(remembered, Bounds, default));
    }
}
