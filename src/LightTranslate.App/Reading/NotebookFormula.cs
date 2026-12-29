using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using Brushes = System.Windows.Media.Brushes;
using Size = System.Windows.Size;

namespace LightTranslate.App;

/// <summary>把笔记作者输入的数学式排到白色底图上。所有图像处理都在本机内存中进行。</summary>
internal static class NotebookFormula
{
    internal static byte[]? Render(MathTextPart part, Dispatcher dispatcher, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (dispatcher.HasShutdownStarted) throw new OperationCanceledException(token);
        return dispatcher.CheckAccess() ? Draw(part) :
            dispatcher.Invoke(() => Draw(part), DispatcherPriority.Background, token);
    }

    private static byte[]? Draw(MathTextPart part)
    {
        if (part.Kind == MathTextKind.Text || !MathTextView.SafeToRender(part.Content)) return null;
        try
        {
            var control = new MathFontFormulaView(LatexRenderPolicy.Prepare(part.Content),
                part.Kind == MathTextKind.DisplayMath ? 21 : 16) { Foreground = Brushes.Black };
            control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = control.DesiredSize;
            if (size.Width <= 4 || size.Height <= 4 || size.Width > 1650 || size.Height > 820) return null;
            control.Arrange(new Rect(size));
            control.UpdateLayout();
            var target = new RenderTargetBitmap((int)Math.Ceiling(size.Width * 3), (int)Math.Ceiling(size.Height * 3),
                288, 288, PixelFormats.Pbgra32);
            var paper = new DrawingVisual();
            using (var drawing = paper.RenderOpen())
                drawing.DrawRectangle(Brushes.White, null, new Rect(0, 0, size.Width + 1, size.Height + 1));
            target.Render(paper);
            target.Render(control);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(target));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception error) when (error is not OutOfMemoryException and not OperationCanceledException)
        {
            // WpfMath 不支持的语法由文档生成器完整保留并报告。
            return null;
        }
    }
}
