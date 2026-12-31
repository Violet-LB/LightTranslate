using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.App;

internal static class MathStreamChecks
{
    internal static void Run(Action<bool, string> check, Action pump)
    {
        var built = new MathTextView { Role = ReadingRole.Translation, Width = 326 };
        var direct = new MathTextView { Role = ReadingRole.Translation, Width = 326 };
        // RenderTargetBitmap 会包含元素相对于父容器的布局偏移。两条独立渲染路径使用相同的视口原点。
        var page = new Grid { HorizontalAlignment = HorizontalAlignment.Left, Background = Brushes.White };
        built.VerticalAlignment = direct.VerticalAlignment = VerticalAlignment.Top;
        page.Children.Add(built);
        page.Children.Add(direct);
        var window = new Window
        {
            Width = 740,
            Height = 700,
            Left = -19000,
            Top = -19000,
            ShowInTaskbar = false,
            ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Content = new ScrollViewer { Content = page }
        };
        string[] cases =
        [
            "先验证 $a^2$，再看后面的 $b_i$。\n\n下行\n不要吞掉空行。",
            @"先看 $x_i$ 和 $y_{i}$，再求和：$$\sum_{i=1}^{n}\frac{x_i}{y_i}$$。最后一项 $x_n$。",
            "结果为：\\[p=0.1\\]\r\n注意\r\n阈值。\\(z_1\\)\r\n\r\n第 2 段。",
            "先有 $a_i$，追加 $x$2 需要重新判断边界。",
            "系数 $\\theta$，错误项 $\\badcommand{q}$，随后恢复 $\\mathbb{E}[Y]$。",
            "分隔符 $a$$b$，下一条 \\begin{align*}a&=x\\\\b&=y\\end{align*}\n说明。",
            "前导 $x_i$。\n```math\n\\frac{1}{n}\n```\n不把 `$code$` 当作公式。",
            "系数 $a$。\nR = \\frac{TP}{TP+FN}\n补充说明。",
            "$\\hat{\\theta}$\n\n$$\\begin{bmatrix}1&2\\\\3&4\\end{bmatrix}$$\n下一段 $\\alpha\\in\\mathbb{R}$。",
            "第一个 $A$。\n$$" + FormulaDiagnostics.Cases[^1] + "$$\n在窄栏中横向滚动阅读。"
        ];
        static string Structure(MathTextView view)
        {
            var text = new TextRange(view.Document.ContentStart, view.Document.ContentEnd).Text;
            var blocks = string.Join("|", view.Document.Blocks.Select(b => b is Paragraph p
                ? string.Join(" ", p.Inlines.Select(i => i is Run r ? "T:" + r.Text : i.GetType().Name))
                : b.GetType().Name));
            var formulas = string.Join(";", view.FormulaElements.Select(AutomationProperties.GetName));
            return $"{view.RenderedFormulaCount}/{view.FallbackFormulaCount} {blocks} {text} {formulas}";
        }
        static byte[] Pixels(MathTextView view)
        {
            var width = (int)Math.Ceiling(view.ActualWidth);
            var height = (int)Math.Ceiling(view.ActualHeight);
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(view);
            var result = new byte[width * height * 4];
            image.CopyPixels(result, width * 4, 0);
            return result;
        }
        try
        {
            window.Show();
            pump();
            var prefixes = 0;
            foreach (var sample in cases)
            {
                built.Text = "";
                for (var i = 1; i <= sample.Length; i++)
                {
                    var prefix = sample[..i];
                    built.Text = prefix;
                    direct.Text = "";
                    direct.Text = prefix;
                    if (Structure(built) != Structure(direct))
                        throw new InvalidOperationException($"流式与整段排版不同，样例 {Array.IndexOf(cases, sample)}，前 {i} 个字符");
                    prefixes++;
                }
                pump();
                window.UpdateLayout();
                pump();
                check(Math.Abs(built.ActualHeight - direct.ActualHeight) < 1, "增量排版不改变最终高度");
                var a = Pixels(built);
                var b = Pixels(direct);
                check(a.Any(channel => channel != 0) && b.Any(channel => channel != 0), "两条路径均绘制了可见内容");
                if (!a.SequenceEqual(b))
                    Console.WriteLine($"pixel difference {a.Zip(b).Count(pair => pair.First != pair.Second)} of {a.Length} bytes");
                check(a.SequenceEqual(b), "最终排版像素一致，样例 " + Array.IndexOf(cases, sample));
                built.SelectAll();
                check(built.SelectedSource == sample, "流式后全选保留源公式");
                built.Selection.Select(built.Document.ContentStart, built.Document.ContentStart);
            }
            built.Text = "系数 $x_i$";
            pump();
            var first = built.FormulaElements.Single();
            built.Text += " 和阈值";
            check(ReferenceEquals(first, built.FormulaElements[0]), "普通追加保留第一条公式及交互状态");
            built.Text += " $z$";
            check(ReferenceEquals(first, built.FormulaElements[0]) && built.FormulaElements.Count == 2, "只新增后一条公式");
            built.Text = "系数 $y_i$ 和阈值";
            check(!ReferenceEquals(first, built.FormulaElements.Single()), "改写已完成公式时重新排版");
            check(prefixes > 400, "覆盖流式前缀");
            Console.WriteLine($"数学流式逐字符校验 {prefixes} 个前缀，{cases.Length} 组完整像素对照。");
        }
        finally { window.Close(); }
    }
}
