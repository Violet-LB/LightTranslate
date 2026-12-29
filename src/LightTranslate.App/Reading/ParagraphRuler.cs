using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LightTranslate.Core.Reading;
using Brush = System.Windows.Media.Brush;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using ToolTip = System.Windows.Controls.ToolTip;

namespace LightTranslate.App;

/// <summary>用实际的段落顺序定位。章节与摘录只在标记改变时重算，滚动不遍历全文。</summary>
public sealed class ParagraphRuler : Slider
{
    private IReadOnlyList<ReadingParagraph> _rows = [];
    private int[] _chapters = [];
    private int[] _notes = [];
    private int _tipIndex = -1;
    private bool _updating;
    private readonly ToolTip _preview = new() { MaxWidth = 350, Padding = new Thickness(12, 8, 12, 8) };
    private readonly TextBlock _tipText = new() { TextWrapping = TextWrapping.Wrap, LineHeight = 21 };

    internal event Action<int>? Requested;

    public ParagraphRuler()
    {
        _preview.SetResourceReference(BackgroundProperty, "ReaderPaper");
        _preview.SetResourceReference(ForegroundProperty, "ReaderInk");
        _preview.SetResourceReference(BorderBrushProperty, "ReaderLine");
        _preview.Content = _tipText;
        ToolTip = _preview;
        ToolTipService.SetInitialShowDelay(this, 130);
        ToolTipService.SetShowDuration(this, 18000);
        ToolTipService.SetBetweenShowDelay(this, 90);
        IsMoveToPointEnabled = IsSnapToTickEnabled = true;
        SmallChange = TickFrequency = 1;
        Minimum = 0;
        Cursor = System.Windows.Input.Cursors.Hand;
    }

    internal void SetRows(IReadOnlyList<ReadingParagraph> rows)
    {
        _rows = rows;
        _tipIndex = -1;
        _updating = true;
        Maximum = Math.Max(0, rows.Count - 1);
        LargeChange = Math.Max(1, rows.Count / 10);
        _updating = false;
        UpdateMarks();
    }

    internal void UpdateMarks()
    {
        _chapters = _rows.Where(p => p.Anchor.IsHeading).Select(p => p.Anchor.Index).ToArray();
        _notes = _rows.Where(p => p.Note is not null || p.Flagged).Select(p => p.Anchor.Index).ToArray();
        _tipIndex = -1;
        InvalidateVisual();
    }

    internal void SelectParagraph(int index)
    {
        _updating = true;
        Value = index;
        _updating = false;
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        if (!_updating && !IsMouseCaptureWithin && _rows.Count > 0) Requested?.Invoke((int)Math.Round(newValue));
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(System.Windows.Input.MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_updating && _rows.Count > 0) Requested?.Invoke((int)Math.Round(Value));
    }

    protected override void OnMouseMove(System.Windows.Input.MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (_rows.Count == 0) return;
        var ratio = Math.Clamp((args.GetPosition(this).X - 6) / Math.Max(1, ActualWidth - 12), 0, 1);
        var index = (int)Math.Round(ratio * Maximum);
        if (_tipIndex == index) return;
        _tipIndex = index;
        var row = _rows[index];
        var excerpt = row.Block.Translation ?? row.Source;
        _tipText.Text = row.Reference + "  ·  " + row.Label +
            (row.Flagged ? "  ·  待核对" : "") + (row.Note is { } note ? "  ·  " + note.Category : "") + "\n" + ReadingGuide.Snippet(excerpt, length: 68);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 14 || _rows.Count <= 1) return;
        var y = ActualHeight / 2;
        var gap = (ActualWidth - 12) / Maximum;
        Brush Ink(string key) => (Brush)FindResource(key);
        dc.DrawRoundedRectangle(Ink("ReaderTint"), null, new Rect(6, y - 2, ActualWidth - 12, 4), 2, 2);
        dc.DrawRoundedRectangle(Ink("ReaderJade"), null, new Rect(6, y - 2, Value * gap, 4), 2, 2);
        var line = new Pen(Ink("ReaderSubtle"), 1);
        double last = -20;
        foreach (var i in _chapters)
        {
            var x = 6 + i * gap;
            if (x - last < 5) continue;
            dc.DrawLine(line, new Point(x, y - 4), new Point(x, y + 4));
            last = x;
        }
        last = -20;
        var noteInk = Ink("ReaderSun");
        foreach (var i in _notes)
        {
            var x = 6 + i * gap;
            if (x - last < 5) continue;
            dc.DrawEllipse(noteInk, null, new Point(x, y), 2.8, 2.8);
            last = x;
        }
    }
}
