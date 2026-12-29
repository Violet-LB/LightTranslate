namespace LightTranslate.Core.Geometry;

/// <summary>
/// 设置页「记住翻译卡片的尺寸」的状态：开关加上记忆值。
/// </summary>
public readonly record struct RememberedCardSize(
    bool IsEnabled,
    ScreenSize? Size)
{
    public static RememberedCardSize Disabled => new(false, null);
}

/// <summary>
/// 卡片自身的尺寸边界，取自 TranslationCardWindow.xaml 的
/// MinWidth/MaxWidth/MinHeight/MaxHeight。
/// </summary>
public readonly record struct CardSizeBounds(
    double MinimumWidth,
    double MaximumWidth,
    double MinimumHeight,
    double MaximumHeight);

public static class CardSizePolicy
{
    // 存储层的宽松合理性边界，故意比卡片的 Min/Max 宽：这里只拦明显损坏的
    // 数据，真正的 UI 边界由卡片按自身边界决定，避免两处数字需要同步。
    public const double MinimumStorableSize = 100;

    public const double MaximumStorableSize = 4000;

    // 记忆尺寸不许占满整个工作区：卡片不可激活、没有系统边框，一旦底部
    // 按钮栏被推到屏幕外，用户没有任何可点的东西把它拉回来。
    public const double MaximumWorkAreaFraction = 0.9;

    /// <summary>
    /// 读取设置时的拒绝式校验：非有限值或明显越界的值一律当作「没有记忆
    /// 尺寸」，行为退回内容自适应，也就是升级前的行为。
    /// </summary>
    public static ScreenSize? Sanitize(ScreenSize? remembered)
    {
        if (remembered is not { } size)
        {
            return null;
        }

        return IsStorable(size.Width) && IsStorable(size.Height)
            ? size
            : null;
    }

    /// <summary>
    /// 卡片进入完成态时应采用的尺寸；返回 null 表示不干预，交给内容自适应。
    /// </summary>
    public static ScreenSize? Resolve(
        RememberedCardSize remembered,
        CardSizeBounds bounds,
        ScreenSize workArea)
    {
        if (!remembered.IsEnabled ||
            remembered.Size is not { } size ||
            !double.IsFinite(size.Width) ||
            !double.IsFinite(size.Height) ||
            !double.IsFinite(workArea.Width) ||
            !double.IsFinite(workArea.Height))
        {
            return null;
        }

        // 工作区读不到时（窗口服务返回 default）当作「没有工作区约束」，
        // 而不是把尺寸压到卡片下限——后者会静默把用户的卡片改小。
        var hasWorkArea = workArea.Width > 0 && workArea.Height > 0;

        return new ScreenSize(
            ClampWithinWorkArea(
                size.Width,
                bounds.MinimumWidth,
                bounds.MaximumWidth,
                hasWorkArea ? workArea.Width : double.PositiveInfinity),
            ClampWithinWorkArea(
                size.Height,
                bounds.MinimumHeight,
                bounds.MaximumHeight,
                hasWorkArea ? workArea.Height : double.PositiveInfinity));
    }

    private static bool IsStorable(double value) =>
        double.IsFinite(value) &&
        value >= MinimumStorableSize &&
        value <= MaximumStorableSize;

    // Math.Clamp 内部只是两次比较，NaN 会被原样放行，所以非有限值必须在
    // 进来之前挡掉。工作区比卡片下限还小时，Math.Max 让它退回下限，而不是
    // 算出一个更小、更离谱的值；workAreaLength 为 +∞ 时上限就是卡片的
    // maximum，等于不施加工作区约束。
    private static double ClampWithinWorkArea(
        double value,
        double minimum,
        double maximum,
        double workAreaLength)
    {
        var upper = Math.Max(
            minimum,
            Math.Min(
                maximum,
                workAreaLength * MaximumWorkAreaFraction));
        return Math.Clamp(value, minimum, upper);
    }
}
