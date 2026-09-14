namespace LightTranslate.Core.Translation;

/// <summary>
/// 钉住卡片的取舍规则。调用方传入的都是「钉住先后序」上的下标与数量，
/// 下标 0 是最早钉住的、最后一个是最新钉住的。
/// </summary>
public static class CardPinPolicy
{
    /// <summary>
    /// 超过上限时该收起的钉住卡下标；未超限返回 <see langword="null" />。
    /// 收最早钉住的那张，让用户刚钉下的内容不会被立刻顶掉。
    /// </summary>
    public static int? SelectEvictionIndex(
        int pinnedCount,
        int maximumPinned)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pinnedCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            maximumPinned);

        return pinnedCount > maximumPinned ? 0 : null;
    }

    /// <summary>
    /// 按 Esc 时该收起哪一张：优先收未钉住的当前卡片；它已经收起或本来就
    /// 没有时，改收最近钉住的那张，让连按 Esc 能逐张把屏幕收干净。
    /// </summary>
    public static CardDismissTarget SelectEscapeTarget(
        bool hasVisibleActiveCard,
        int pinnedCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(pinnedCount);

        if (hasVisibleActiveCard)
        {
            return CardDismissTarget.ActiveCard;
        }

        return pinnedCount > 0
            ? CardDismissTarget.LatestPinnedCard
            : CardDismissTarget.None;
    }
}
