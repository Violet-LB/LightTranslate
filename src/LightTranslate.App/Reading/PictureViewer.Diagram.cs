using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Point = System.Windows.Point;

namespace LightTranslate.App;

public partial class PictureViewer
{
    private bool _diagram;
    private DiagramLabel? _currentLabel, _pressLabel;
    private Point _startLabel;
    private IReadOnlyList<DiagramLabel> _labels = [];
    internal event Action<DiagramLabel>? LabelSelected;

    internal void ShowDiagram(BitmapSource image, string title, IReadOnlyList<DiagramLabel> labels)
    {
        Close(false);
        _diagram = true;
        _labels = labels;
        Back.Visibility = MemoLine.Visibility = Visibility.Collapsed;
        Caption.Text = title;
        Hint.Text = labels.Count == 0 ? "滚轮缩放　·　拖动平移　·　双击还原" :
            "点击图中文字　·　滚轮缩放　·　双击还原";
        Stage.MouseLeave -= LeaveLabels;
        Stage.MouseLeave += LeaveLabels;
        Artwork.Source = image;
        Visibility = Visibility.Visible;
        UpdateLayout();
        RenderImage(image);
    }

    internal void Highlight(DiagramLabel? label, bool center = false)
    {
        _currentLabel = label;
        if (center && _view.Zoom > 1 && label != null)
        {
            var box = NodeBox(label);
            _view = _view.Pan(_view.Stage.Width / 2 - box.CenterX, _view.Stage.Height / 2 - box.CenterY);
            Paint();
        }
        UpdateMarker();
    }

    private void UpdateMarker()
    {
        if (!_diagram) return;
        Mark(Marked, _currentLabel);
        Mark(Hovered, null);
    }

    private void LeaveLabels(object sender, System.Windows.Input.MouseEventArgs e) => Mark(Hovered, null);

    internal DiagramLabel? DiagramAt(Point point)
    {
        if (!_diagram || _view.Bounds.IsEmpty) return null;
        var target = new ScreenRect(point.X, point.Y, 0, 0);
        return _labels.Where(l => NodeBox(l).Contains(target, 2))
            .MinBy(l => Math.Abs(NodeBox(l).CenterY - point.Y) + Math.Abs(NodeBox(l).CenterX - point.X) * .08);
    }

    private ScreenRect NodeBox(DiagramLabel label)
    {
        var b = _view.Bounds;
        var r = label.Box;
        return new(b.Left + b.Width * r.Left, b.Top + b.Height * r.Top, b.Width * r.Width, b.Height * r.Height);
    }

    private void Mark(Border marker, DiagramLabel? label)
    {
        if (label == null || _view.Bounds.IsEmpty)
        {
            marker.Visibility = Visibility.Collapsed;
            return;
        }
        var box = NodeBox(label).Inflate(3.5);
        Canvas.SetLeft(marker, box.Left);
        Canvas.SetTop(marker, box.Top);
        marker.Width = box.Width;
        marker.Height = box.Height;
        marker.Visibility = Visibility.Visible;
    }

    private void ClearDiagram()
    {
        _diagram = false;
        _pressLabel = _currentLabel = null;
        _labels = [];
        Marked.Visibility = Hovered.Visibility = Visibility.Collapsed;
    }
}
