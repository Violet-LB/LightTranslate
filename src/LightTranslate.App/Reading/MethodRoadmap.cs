using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Pen = System.Windows.Media.Pen;

namespace LightTranslate.App;

internal sealed record MethodRoadmap(BitmapSource Image, DiagramLabel[] Labels)
{
    // 无图论文的路线按原文依据排布。这是阅读提示，不能当成论文中的实验流程。
    internal static MethodRoadmap Make(MethodLesson lesson, bool practice)
    {
        const double width = 1120;
        const double row = 130;
        var height = 129 + lesson.Steps.Count * row;
        var image = new DrawingVisual();
        var labels = new List<DiagramLabel>();
        var ink = new SolidColorBrush(Color.FromRgb(27, 51, 77));
        var accent = new SolidColorBrush(Color.FromRgb(173, 61, 37));
        var muted = new SolidColorBrush(Color.FromRgb(83, 96, 109));
        var rule = new Pen(new SolidColorBrush(Color.FromRgb(204, 213, 221)), 2);
        using (var dc = image.RenderOpen())
        {
            void Text(string value, double x, double y, double size, Brush brush, double maxWidth,
                bool bold = false, int lines = 1)
            {
                var face = new Typeface(new FontFamily("Segoe UI, Microsoft YaHei UI"), FontStyles.Normal,
                    bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                var line = new FormattedText(value.ReplaceLineEndings(" "), CultureInfo.CurrentCulture,
                    System.Windows.FlowDirection.LeftToRight, face, size, brush, 1)
                {
                    MaxTextWidth = maxWidth,
                    MaxLineCount = lines,
                    Trimming = TextTrimming.CharacterEllipsis
                };
                dc.DrawText(line, new(x, y));
            }

            dc.DrawRectangle(Brushes.White, null, new(0, 0, width, height));
            Text(practice ? "不看答案，试着讲一遍" : "论文阅读路线", 42, 28, 34, ink, 570, true);
            Text(lesson.Generated ? "轻译整理  /  模型讲解，需核对" : "轻译整理  /  依据原文段落", 700, 38, 23, muted, 400);
            dc.DrawLine(new Pen(ink, 3), new(43, 91), new(width - 43, 91));
            for (var i = 0; i < lesson.Steps.Count; i++)
            {
                var step = lesson.Steps[i];
                var y = 99 + row * i;
                if (i != 0) dc.DrawLine(rule, new(130, y), new(width - 42, y));
                var point = new System.Windows.Point(75, y + 41);
                if (i < lesson.Steps.Count - 1) dc.DrawLine(rule, point, new(75, y + row + 41));
                dc.DrawEllipse(ink, null, point, 24, 24);
                Text((i + 1).ToString(), 67, y + 23, 25, Brushes.White, 42, true);
                Text(step.Title, 130, y + 18, 29, ink, 690, true);
                Text(step.Source?.Reference ?? "待核对", 864, y + 25, 21, accent, 220);
                var summary = practice ? step.Question : step.Answer.Length > 0 ? step.Answer : step.Quote;
                Text(summary, 130, y + 61, 22, muted, 928, lines: 2);
                var box = new ScreenRect(36 / width, (y + 4) / height, (width - 72) / width, (row - 8) / height);
                labels.Add(new(i + 1, step.Title, box));
            }
        }
        var result = new RenderTargetBitmap((int)width * 2, (int)height * 2, 192, 192, PixelFormats.Pbgra32);
        result.Render(image);
        result.Freeze();
        return new(result, labels.ToArray());
    }

    internal static byte[] Png(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }
}
