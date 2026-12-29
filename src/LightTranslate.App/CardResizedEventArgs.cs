using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

/// <summary>
/// 用户拖完卡片边缘后上报的尺寸（DIP）。卡片只报事件、不碰设置：
/// 落盘由控制器转交给组合根，卡片始终不是设置的所有者。
/// </summary>
public sealed class CardResizedEventArgs(ScreenSize size) : EventArgs
{
    public ScreenSize Size { get; } = size;
}
