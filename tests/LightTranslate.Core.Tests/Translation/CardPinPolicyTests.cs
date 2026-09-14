using LightTranslate.Core.Translation;

namespace LightTranslate.Core.Tests.Translation;

public sealed class CardPinPolicyTests
{
    [Theory]
    [InlineData(0, 5)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    public void SelectEvictionIndex_AtOrBelowLimit_ReturnsNull(
        int pinnedCount,
        int maximumPinned)
    {
        var index = CardPinPolicy.SelectEvictionIndex(
            pinnedCount,
            maximumPinned);

        Assert.Null(index);
    }

    [Fact]
    public void SelectEvictionIndex_OverLimit_ReturnsOldestPinned()
    {
        var index = CardPinPolicy.SelectEvictionIndex(
            pinnedCount: 6,
            maximumPinned: 5);

        Assert.Equal(0, index);
    }

    [Fact]
    public void SelectEvictionIndex_NegativeMaximum_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CardPinPolicy.SelectEvictionIndex(0, 0));
    }

    [Fact]
    public void SelectEscapeTarget_VisibleActiveCard_ClosesActiveCard()
    {
        // 即使屏幕上还钉着别的卡片，Esc 也应该先收未钉住的那张。
        var target = CardPinPolicy.SelectEscapeTarget(
            hasVisibleActiveCard: true,
            pinnedCount: 3);

        Assert.Equal(CardDismissTarget.ActiveCard, target);
    }

    [Fact]
    public void SelectEscapeTarget_NoVisibleActiveCard_ClosesLatestPinned()
    {
        var target = CardPinPolicy.SelectEscapeTarget(
            hasVisibleActiveCard: false,
            pinnedCount: 2);

        Assert.Equal(
            CardDismissTarget.LatestPinnedCard,
            target);
    }

    [Fact]
    public void SelectEscapeTarget_NothingOpen_ReturnsNone()
    {
        var target = CardPinPolicy.SelectEscapeTarget(
            hasVisibleActiveCard: false,
            pinnedCount: 0);

        Assert.Equal(CardDismissTarget.None, target);
    }
}
