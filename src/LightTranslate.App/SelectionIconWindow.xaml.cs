using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LightTranslate.Core.Geometry;

namespace LightTranslate.App;

public partial class SelectionIconWindow : Window
{
    private const int WmDpiChanged = 0x02E0;

    private ScreenRect _physicalRect;

    public SelectionIconWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            WindowPlacementService.MakeNonActivating(this);
            if (PresentationSource.FromVisual(this) is HwndSource source)
            {
                source.AddHook(WndProcHook);
            }
        };
    }

    public event EventHandler? TranslationRequested;

    public void ShowNear(ScreenPoint anchor) =>
        _physicalRect = WindowPlacementService.PlaceAndShow(
            this,
            anchor,
            new ScreenSize(32, 32));

    private nint WndProcHook(
        nint hwnd,
        int message,
        nint wParam,
        nint lParam,
        ref bool handled)
    {
        if (message != WmDpiChanged)
        {
            return nint.Zero;
        }

        // Let WPF finish its own DPI handling first: it rescales the content
        // and applies the system suggested rect, which is derived from the
        // pre-move window size and can be smaller than the icon. Re-asserting
        // the intended physical rect afterwards keeps the 32 DIP icon complete
        // no matter which monitor or scale it appears on.
        _ = Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                if (IsVisible && _physicalRect.Width > 0)
                {
                    WindowPlacementService.ApplyPhysicalRect(
                        this,
                        new ScreenPoint(_physicalRect.X, _physicalRect.Y),
                        new ScreenSize(
                            _physicalRect.Width,
                            _physicalRect.Height));
                }
            }));
        return nint.Zero;
    }

    private void TranslateButton_OnClick(object sender, RoutedEventArgs e) =>
        TranslationRequested?.Invoke(this, EventArgs.Empty);
}
