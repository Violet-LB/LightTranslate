namespace LightTranslate.App;

public sealed class LatexRequestedEventArgs(
    string text,
    byte[]? png,
    bool replaceTranslation = false) : EventArgs
{
    public bool ReplaceTranslation { get; } = replaceTranslation;
    public string Text { get; } = text;

    // 借用，不是移交：数组所有权仍归卡片，卡片关闭时会清零它。
    // 订阅方只能在本次事件内同步读取——转换成请求体的那一步是同步的，
    // 所以不能在 await 之后再碰这个数组。
    public byte[]? Png { get; } = png;
}
