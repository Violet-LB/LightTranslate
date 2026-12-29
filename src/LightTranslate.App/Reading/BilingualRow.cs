using System.Windows;
using System.Windows.Controls;
using Panel = System.Windows.Controls.Panel;
using Size = System.Windows.Size;

namespace LightTranslate.App;

/// <summary>保留原有的两份正文控件。切布局时无需重建公式，也不会出现两份可选文字。</summary>
public sealed class BilingualRow : Panel
{
    public static readonly DependencyProperty ParallelProperty = DependencyProperty.Register(nameof(Parallel),
        typeof(bool), typeof(BilingualRow), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool Parallel
    {
        get => (bool)GetValue(ParallelProperty);
        set => SetValue(ParallelProperty, value);
    }

    // 回收中的条目仍可能带着旧的可用宽度。由列表视口显式约束，防止窄窗复用宽屏并排列。
    public static readonly DependencyProperty ViewWidthProperty = DependencyProperty.Register(nameof(ViewWidth),
        typeof(double),typeof(BilingualRow),new FrameworkPropertyMetadata(double.PositiveInfinity,
            FrameworkPropertyMetadataOptions.AffectsMeasure, (d,e) =>
            {
                if ((double)e.NewValue < 710) ((BilingualRow)d).IsParallel=false;
            }));
    public double ViewWidth { get=>(double)GetValue(ViewWidthProperty); set=>SetValue(ViewWidthProperty,value); }

    internal bool IsParallel { get; private set; }

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count != 2) return default;
        IsParallel = Parallel && ViewWidth>=710 && double.IsFinite(available.Width) && available.Width >= 640;
        var left = InternalChildren[0];
        var right = InternalChildren[1];
        var half = available.Width / 2;
        left.Measure(new Size(IsParallel ? half - 19 : available.Width, double.PositiveInfinity));
        right.Measure(new Size(IsParallel ? half : available.Width, double.PositiveInfinity));
        var h = IsParallel ? Math.Max(left.DesiredSize.Height, right.DesiredSize.Height) :
            left.DesiredSize.Height + right.DesiredSize.Height + Gap;
        var width = double.IsFinite(available.Width) ? available.Width : Math.Max(left.DesiredSize.Width, right.DesiredSize.Width);
        return new Size(width, h);
    }

    private double Gap => InternalChildren[0].DesiredSize.Height > 0 && InternalChildren[1].DesiredSize.Height > 0 ? 6 : 0;

    protected override Size ArrangeOverride(Size size)
    {
        if (InternalChildren.Count != 2) return size;
        var half = size.Width / 2;
        var left = InternalChildren[0];
        var right = InternalChildren[1];
        left.Arrange(new Rect(0, 0, IsParallel ? Math.Max(0, half - 19) : size.Width, left.DesiredSize.Height));
        right.Arrange(IsParallel ? new Rect(half, 0, half, right.DesiredSize.Height) :
            new Rect(0, left.DesiredSize.Height + Gap, size.Width, right.DesiredSize.Height));
        return size;
    }
}
