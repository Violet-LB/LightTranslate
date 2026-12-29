namespace LightTranslate.Core.Translation;

/// <summary>
/// 按 Esc 时该收起哪一个翻译卡片。
/// </summary>
public enum CardDismissTarget
{
    /// <summary>屏幕上没有可收起的卡片。</summary>
    None,

    /// <summary>未钉住的当前卡片，优先收它。</summary>
    ActiveCard,

    /// <summary>最近钉住的那张卡片。</summary>
    LatestPinnedCard
}
