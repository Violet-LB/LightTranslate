using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using ToolTip = System.Windows.Controls.ToolTip;
using ToolTipService = System.Windows.Controls.ToolTipService;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using System.Windows.Threading;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Selection;

namespace LightTranslate.App;

public partial class SelectionIconWindow : Window
{
    private const int WmDpiChanged = 0x02E0;

    private ScreenRect _physicalRect;
    private bool _hintBelow;
    private readonly List<ToolTip> _hints = [];
    internal ToolTip Feedback { get; }
    private readonly DispatcherTimer _expiry = new() { Interval = TimeSpan.FromSeconds(8) };
    private readonly DispatcherTimer _feedback = new() { Interval = TimeSpan.FromMilliseconds(950) };

    public SelectionIconWindow()
    {
        InitializeComponent();
        Feedback = CreateHint(Palette, "");
        foreach (var action in new[] { Mini, Primary, Interpret, Study, Speak, Copy, Collect, OpenTray })
        {
            var hint = CreateHint(action, (string)action.ToolTip);
            _hints.Add(hint);
            action.ToolTip = hint;
            ToolTipService.SetPlacement(action, PlacementMode.Custom);
            action.ToolTipOpening += (_, e) => e.Handled = Feedback.IsOpen;
        }
        _expiry.Tick += (_, _) =>
        {
            if (IsMouseOver) return;
            _expiry.Stop();
            Expired?.Invoke();
        };
        _feedback.Tick += (_, _) => HideFeedback();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) { _expiry.Stop(); CloseHints(); }
        };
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
    internal event Action<string>? ActionRequested;
    internal event Action? Expired;

    public void ShowNear(ScreenPoint anchor) => ShowActions(anchor, null, "翻译", true, 0);

    internal void ShowActions(ScreenPoint anchor, ScreenRect? bounds, string label, bool compact, int count, bool interpret = false)
    {
        CloseHints();
        PrimaryText.Text = label;
        Interpret.Visibility = interpret && !compact ? Visibility.Visible : Visibility.Collapsed;
        Mini.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
        Palette.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SetCount(count);
        // 译英文、分段读及两位数的摘录数都要占够宽度。窗口和避让算法共用实际测量值。
        var size = new ScreenSize(32, 32);
        if (!compact)
        {
            Palette.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            size = new ScreenSize(Math.Ceiling(Palette.DesiredSize.Width)+2, Math.Ceiling(Palette.DesiredSize.Height)+2);
        }
        var target = compact ? size.Width / 2 : Palette.Margin.Left + Palette.Padding.Left +
            Palette.BorderThickness.Left + Primary.DesiredSize.Width / 2;
        _physicalRect = WindowPlacementService.PlaceAndShow(this, anchor, size, bounds, avoidPointer: true, actionOffset: target);
        _hintBelow = _physicalRect.CenterY >= anchor.Y;
        _expiry.Stop();
        _expiry.Start();
    }

    internal void SetCount(int count)
    {
        TrayCount.Text = count.ToString();
        OpenTray.IsEnabled = count > 0;
    }

    private ToolTip CreateHint(FrameworkElement target, string text) => new()
    {
        Content = text,
        PlacementTarget = target,
        Placement = PlacementMode.Custom,
        CustomPopupPlacementCallback = PlaceHint,
        Style = (Style)Palette.FindResource("Hint"),
        IsHitTestVisible = false,
        StaysOpen = true
    };

    // 以控件边缘为基准，优先向远离选文的一侧展开。让 WPF 在工作区边缘翻转或横移。
    private CustomPopupPlacement[] PlaceHint(Size tip, Size target, Point offset)
    {
        var x = (target.Width - tip.Width) / 2;
        var gap = Math.Max(8, target.Height * .42);
        var below = new CustomPopupPlacement(new Point(x, target.Height + gap), PopupPrimaryAxis.Horizontal);
        var above = new CustomPopupPlacement(new Point(x, -tip.Height - gap), PopupPrimaryAxis.Horizontal);
        return _hintBelow ? [below, above] : [above, below];
    }

    internal void Report(string message)
    {
        CloseHints();
        if (!IsVisible || !Palette.IsVisible) return;
        Feedback.Content = message;
        Feedback.IsOpen = true;
        _feedback.Start();
    }

    private void CloseHints()
    {
        HideFeedback();
        foreach (var hint in _hints) hint.IsOpen = false;
    }

    private void HideFeedback()
    {
        _feedback.Stop();
        Feedback.IsOpen = false;
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string action }) ActionRequested?.Invoke(action);
    }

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
