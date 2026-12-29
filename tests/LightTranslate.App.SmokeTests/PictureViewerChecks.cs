using System.Windows;
using System.Windows.Input;
using LightTranslate.App;

internal static class PictureViewerChecks
{
    internal static void Open(FrameworkElement frame)
    {
        var click = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
        };
        frame.RaiseEvent(click);
    }

    internal static bool Press(PictureViewer viewer, Key key)
    {
        var input = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(viewer), Environment.TickCount, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        viewer.RaiseEvent(input);
        return input.Handled;
    }

    internal static void Inspect(Window owner, FrameworkElement frame, PictureViewer detail,
        Action pump, Action<bool, string> check, string filename)
    {
        Open(frame);
        pump();
        check(detail.IsOpen && detail.IsVisible && detail.Viewport.Zoom == 1 && !detail.Viewport.Bounds.IsEmpty &&
            detail.Artwork.Source != null, "打开笔记图片并适合窗口");
        var rect = detail.Viewport.Bounds;
        check(rect.Width <= detail.Stage.ActualWidth + 1 && rect.Height <= detail.Stage.ActualHeight + 1, "整图不裁边");
        ReadingWorkspaceChecks.Capture(owner, filename);
        check(Press(detail, Key.OemPlus) && detail.Viewport.Zoom > 1, "键盘放大图片");
        check(Press(detail, Key.Home) && detail.Viewport.Zoom == 1, "还原图片比例");
        check(Press(detail, Key.E) && detail.MemoHost.Child is System.Windows.Controls.TextBox { IsKeyboardFocusWithin: true },
            "按 E 继续在大图下书写");
        pump();
        ReadingWorkspaceChecks.Capture(owner, filename + "-writing");
        check(Press(detail, Key.Escape) && !detail.IsOpen && detail.Artwork.Source == null, "Esc 关闭图片并释放图像");
        pump();
        check(detail.MemoHost.Child == null, "返回原位置后编辑框不留在预览里");
    }
}
