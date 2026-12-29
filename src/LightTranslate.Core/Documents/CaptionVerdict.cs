namespace LightTranslate.Core.Documents;

/// <summary>
/// 图注/表注判定结果。
/// </summary>
public sealed record CaptionVerdict(
    DocumentBlockKind Kind,
    bool IsCaption,
    string Reason)
{
    public static readonly CaptionVerdict NotCaption =
        new(DocumentBlockKind.Body, false, "未命中图注/表注规则");
}

/// <summary>
/// 邻近版面块：用于"图注必须紧贴图/表"的距离判定。
/// </summary>
public sealed record DocumentNeighbor(
    DocumentBlockKind Kind,
    LightTranslate.Core.Geometry.ScreenRect Rect);
