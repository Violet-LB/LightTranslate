namespace LightTranslate.Core.Documents;

/// <summary>
/// 读取结果。<see cref="Layout"/> 为 null 表示读取失败，此时 <see cref="Message"/>
/// 是可直接展示给用户的中文说明。
/// </summary>
public sealed record DocumentSource(
    bool Succeeded,
    DocumentLayout? Layout,
    string Message)
{
    public static DocumentSource Ok(DocumentLayout layout) =>
        new(true, layout, string.Empty);

    public static DocumentSource Failed(string message) =>
        new(false, null, message);
}
