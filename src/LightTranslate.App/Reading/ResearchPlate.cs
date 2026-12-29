using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LightTranslate.Core.Reading;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace LightTranslate.App;

/// <summary>
/// 解析函数的等轴测投影，橙色曲线为 y = 0。按从后向前的顺序画网格，遮挡背面。
/// 只缓存两套冻结矢量图，调整窗口大小或显示器 DPI 时不重采样。
/// </summary>
public sealed class ResearchPlate : FrameworkElement
{
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(nameof(Ink),
        typeof(Brush), typeof(ResearchPlate), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Ink
    {
        get => (Brush?)GetValue(InkProperty);
        set => SetValue(InkProperty, value);
    }

    private static readonly Lazy<DrawingGroup> Day = new(() => DrawPlot(false));
    private static readonly Lazy<DrawingGroup> Night = new(() => DrawPlot(true));

    protected override void OnRender(DrawingContext drawingContext)
    {
        var dark = Ink is SolidColorBrush { Color.G: > 160 };
        drawingContext.DrawDrawing(dark ? Night.Value : Day.Value);
    }

    private static DrawingGroup DrawPlot(bool dark)
    {
        var graphic = new DrawingGroup();
        static Color Rgb(int rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        SolidColorBrush Ink(int light, int night) => new(Rgb(dark ? night : light));
        var tick = Ink(0x7B7771, 0xACA69F);
        var axis = new Pen(tick, .85);
        var mesh = new Pen(Ink(0x395981, 0xA1B8DB), .68) { LineJoin = PenLineJoin.Round };
        var section = new Pen(Ink(0xB94122, 0xF59771), 2.15) { LineJoin = PenLineJoin.Round };
        var text = Ink(0x34455A, 0xB8C7DF);
        var fill = new LinearGradientBrush(dark ? Rgb(0x394E71) : Rgb(0xABC0D5),
            dark ? Rgb(0x252A39) : Rgb(0xF8F8F4), new Point(0, 27), new Point(0, 190))
            { MappingMode = BrushMappingMode.Absolute };

        static Point Project(double x, double y, double z = 0) =>
            new(266 + 49 * x - 29 * y, 154 + 11 * x + 13 * y - 110 * z);

        static StreamGeometry Polyline(IEnumerable<Point> points, bool filled)
        {
            var line = new StreamGeometry();
            using var stream = line.Open();
            var i = 0;
            foreach (var p in points)
            {
                if (i++ == 0) stream.BeginFigure(p, filled, filled);
                else stream.LineTo(p, true, true);
            }
            return line;
        }

        using (var dc = graphic.Open())
        {
            void Label(string value, double x, double y, bool variable = false)
            {
                var font = new Typeface(variable ? "Georgia Italic" : "Segoe UI");
                var run = new FormattedText(value, CultureInfo.InvariantCulture, System.Windows.FlowDirection.LeftToRight,
                    font, variable ? 15 : 11, variable ? text : tick, 1);
                dc.DrawText(run, new Point(x - run.Width / 2, y - run.Height / 2));
            }

            var gridPen = new Pen(Ink(0xD3D9DD, 0x444449), .8) { DashStyle = DashStyles.Dash };
            for (var i = -3; i <= 3; ++i)
            {
                dc.DrawLine(gridPen, Project(-3, i), Project(3, i));
                dc.DrawLine(gridPen, Project(i, -3), Project(i, 3));
            }
            dc.DrawLine(gridPen, Project(-3, 3, .5), Project(-3, -3, .5));
            dc.DrawLine(gridPen, Project(-3, -3), Project(-3, -3, .5));
            dc.DrawLine(gridPen, Project(-3, -3, .5), Project(3, -3, .5));
            dc.DrawLine(gridPen, Project(3, -3), Project(3, -3, .5));
            dc.DrawLine(axis, Project(-3, 3), Project(-3, 3, 1.09));
            for (var i = 0; i <= 10; ++i)
            {
                var point = Project(-3, 3, i / 10d);
                dc.DrawLine(axis, point, new Point(point.X - (i % 5 == 0 ? 5 : 3), point.Y));
                if (i % 5 == 0) Label((i / 10d).ToString("0.#", CultureInfo.InvariantCulture), point.X - 15, point.Y);
            }
            Label("z", 32, 26, true);

            const int steps = 48;
            Point[]? last = null;
            for (var j = 0; j <= steps; j++)
            {
                var y = -3 + 6d * j / steps;
                var row = new Point[steps + 1];
                for (var i = 0; i <= steps; i++)
                {
                    var x = -3 + 6d * i / steps;
                    row[i] = Project(x, y, SurfaceStudy.Value(x, y));
                }
                if (last is not null)
                {
                    dc.DrawGeometry(fill, null, Polyline(last.Concat(row.Reverse()), true));
                    for (var i = 0; i <= steps; ++i) dc.DrawLine(mesh, last[i], row[i]);
                    dc.DrawGeometry(null, j == steps / 2 + 1 ? section : mesh, Polyline(last, false));
                }
                last = row;
            }
            dc.DrawGeometry(null, mesh, Polyline(last!, false));
            dc.DrawLine(axis, Project(-3, 3), Project(3, 3));
            dc.DrawLine(axis, Project(3, 3), Project(3, -3));
            for (var i = -3; i <= 3; ++i)
            {
                var a = Project(i, 3);
                var b = Project(3, i);
                dc.DrawLine(axis, a, new Point(a.X - 2, a.Y + 4));
                dc.DrawLine(axis, b, new Point(b.X + 3, b.Y + 3));
                if (i % 2 != 0) continue;
                Label(i.ToString(CultureInfo.InvariantCulture), a.X - 5, a.Y + 12);
                Label(i.ToString(CultureInfo.InvariantCulture), b.X + 9, b.Y + 10);
            }
            Label("x", 157, 224, true);
            Label("y", 454, 214, true);
            dc.DrawLine(section, new Point(401, 36), new Point(425, 36));
            Label("y = 0", 451, 35, true);
        }
        graphic.Freeze();
        return graphic;
    }
}
