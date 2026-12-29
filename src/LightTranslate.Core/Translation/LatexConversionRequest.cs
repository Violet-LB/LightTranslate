namespace LightTranslate.Core.Translation;

// LaTeX 转写的输入契约：文字与截图至少有一个。
// 截图只在用户开启“发送截图给视觉模型”后才带上，且字节在卡片关闭时清零。
public sealed record LatexConversionRequest
{
    public string Text { get; init; } = string.Empty;

    public ReadOnlyMemory<byte> Png { get; init; }

    public bool HasImage => !Png.IsEmpty;

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    public bool IsEmpty => !HasImage && !HasText;
}
