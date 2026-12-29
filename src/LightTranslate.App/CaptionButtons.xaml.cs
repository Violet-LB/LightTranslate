using System.Windows;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

/// <summary>保留系统标题栏命令及窗口原有的关闭确认过程。</summary>
public partial class CaptionButtons : UserControl
{
    public CaptionButtons() => InitializeComponent();

    private void Action_Click(object sender, RoutedEventArgs args)
    {
        if (Window.GetWindow(this) is not { } host) return;
        switch ((sender as FrameworkElement)?.Tag)
        {
            case "Close": SystemCommands.CloseWindow(host); break;
            case "Min": SystemCommands.MinimizeWindow(host); break;
            case "Max" when host.WindowState == WindowState.Maximized: SystemCommands.RestoreWindow(host); break;
            case "Max": SystemCommands.MaximizeWindow(host); break;
        }
    }
}
