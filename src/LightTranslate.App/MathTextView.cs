using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
using WpfMath.Controls;
using RichTextBox = System.Windows.Controls.RichTextBox;
using Brushes = System.Windows.Media.Brushes;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Cursors = System.Windows.Input.Cursors;

namespace LightTranslate.App;

public enum ReadingRole { Default, Original, SansOriginal, Translation, Title, Heading, Code, Byline, Caption }

// 全部在本机排版，不使用浏览器、远程脚本或外部 TeX 进程。
public sealed class MathTextView : RichTextBox
{
    internal static FontFamily ReadingFontFamily { get; } = new("Noto Sans SC, Microsoft YaHei UI");
    private readonly List<FrameworkElement> _formulas = [];
    private readonly List<ContextMenu> _formulaMenus = [];
    private double _renderedWidth;
    private bool _reflowPending;
    public bool EnableFormulaInteraction { get; set; } = true;
    public event Action<string>? FormulaCopyRequested;
    internal IReadOnlyList<FrameworkElement> FormulaElements => _formulas;

    public MathTextView()
    {
        IsReadOnly = true;
        IsDocumentEnabled = true;
        BorderThickness = new Thickness(0);
        Padding = new Thickness(0);
        Background = Brushes.Transparent;
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(SelectionBrushProperty, "AccentSoftBrush");
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Unloaded += (_, _) => CloseFormulaMenus();
        SizeChanged += (_, _) =>
        {
            if (_reflowPending || Math.Abs(ActualWidth - _renderedWidth) < 24) return;
            _reflowPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                _reflowPending = false;
                if (IsVisible && Math.Abs(ActualWidth - _renderedWidth) >= 24) RenderText();
            }, DispatcherPriority.Loaded);
        };
    }

    public string Text
    {
        get => (string)GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MathTextView),
        new PropertyMetadata(string.Empty, (owner, _) => ((MathTextView)owner).RenderText()));

    public ReadingRole Role
    {
        get => (ReadingRole)GetValue(RoleProperty);
        set => SetValue(RoleProperty, value);
    }

    public static readonly DependencyProperty RoleProperty = DependencyProperty.Register(
        nameof(Role), typeof(ReadingRole), typeof(MathTextView),
        new PropertyMetadata(ReadingRole.Default, (owner, _) => ((MathTextView)owner).RenderText()));

    public double LineFactor
    {
        get => (double)GetValue(LineFactorProperty);
        set => SetValue(LineFactorProperty, value);
    }

    public static readonly DependencyProperty LineFactorProperty = DependencyProperty.Register(
        nameof(LineFactor), typeof(double), typeof(MathTextView),
        new PropertyMetadata(1.0, (owner, _) => ((MathTextView)owner).RenderText()),
        value => value is double number && number is >= 0.8 and <= 1.4);

    public string Highlight
    {
        get => (string)GetValue(HighlightProperty);
        set => SetValue(HighlightProperty, value);
    }

    public static readonly DependencyProperty HighlightProperty = DependencyProperty.Register(
        nameof(Highlight), typeof(string), typeof(MathTextView),
        new PropertyMetadata(string.Empty, (owner, _) => ((MathTextView)owner).RenderText()));

    private void AddText(Paragraph paragraph, string text)
    {
        var term = Highlight;
        var start = 0;
        if (!string.IsNullOrWhiteSpace(term))
        {
            for (var count = 0; count < 250; count++)
            {
                var found = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                if (found > start) paragraph.Inlines.Add(new Run(text[start..found]));
                var run = new Run(text.Substring(found, term.Length));
                run.SetResourceReference(TextElement.BackgroundProperty, "ReaderMark");
                paragraph.Inlines.Add(run);
                start = found + term.Length;
            }
        }
        if (start < text.Length) paragraph.Inlines.Add(new Run(text[start..]));
    }

    public int RenderedFormulaCount { get; private set; }
    public int FallbackFormulaCount { get; private set; }
    public double ReadingScale
    {
        get => (double)GetValue(ReadingScaleProperty);
        set => SetValue(ReadingScaleProperty, value);
    }
    public static readonly DependencyProperty ReadingScaleProperty = DependencyProperty.Register(
        nameof(ReadingScale), typeof(double), typeof(MathTextView),
        new PropertyMetadata(1d, (owner, _) => ((MathTextView)owner).RenderText()),
        value => value is double scale && double.IsFinite(scale) && scale is >= 0.8 and <= 2);

    internal void ScrollToFormula(int index, ScrollViewer viewport)
    {
        if (index < 0 || index >= _formulas.Count) return;
        viewport.UpdateLayout();
        var position = _formulas[index].TranslatePoint(new System.Windows.Point(), viewport);
        viewport.ScrollToVerticalOffset(viewport.VerticalOffset + position.Y - 12);
    }

    private void CloseFormulaMenus()
    {
        foreach (var menu in _formulaMenus) menu.IsOpen = false;
    }

    internal static string SystemFontFor(string latex) =>
        latex.IndexOfAny(['ℂ', 'ℍ', 'ℕ', 'ℙ', 'ℚ', 'ℝ', 'ℤ']) >= 0
            ? "Cambria Math" : "Microsoft YaHei UI";

    private void RenderText()
    {
        CloseFormulaMenus();
        _formulaMenus.Clear();
        _formulas.Clear();
        _renderedWidth = ActualWidth;
        RenderedFormulaCount = 0;
        FallbackFormulaCount = 0;
        var document = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = ReadingFontFamily,
            FontSize = 15.5 * ReadingScale,
            FontWeight = FontWeights.Medium,
            LineHeight = 26 * ReadingScale,
            LineStackingStrategy = LineStackingStrategy.MaxHeight
        };
        if (Role != ReadingRole.Default)
        {
            var heading = Role is ReadingRole.Heading or ReadingRole.Title;
            document.FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal;
            document.FontFamily = Role switch
            {
                ReadingRole.Original or ReadingRole.Title or ReadingRole.Heading or ReadingRole.Byline or ReadingRole.Caption => new FontFamily("Georgia, Cambria, Noto Serif SC, Microsoft YaHei UI"),
                ReadingRole.Translation when System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip >= 1.2 =>
                    new FontFamily("Georgia, Noto Serif SC, Microsoft YaHei UI"),
                ReadingRole.SansOriginal => new FontFamily("Segoe UI, Microsoft YaHei UI"),
                ReadingRole.Code => new FontFamily("Consolas, Microsoft YaHei UI"),
                _ => new FontFamily("Microsoft YaHei UI")
            };
            var size = Role switch
            {
                ReadingRole.Title => 28,
                ReadingRole.Heading => 20,
                ReadingRole.Byline => 14,
                ReadingRole.Caption => 15,
                ReadingRole.Original => 17.5,
                ReadingRole.SansOriginal => 17,
                ReadingRole.Code => 14,
                _ => 15.5
            };
            document.FontSize = size * ReadingScale;
            document.LineHeight = (heading ? size * 1.38 : (Role == ReadingRole.Original ? 29 : Role is ReadingRole.Byline or ReadingRole.Caption ? 23 : 27) * LineFactor) * ReadingScale;
        }
        document.SetResourceReference(TextElement.ForegroundProperty,
            Role switch
            {
                ReadingRole.Default => "TextBrush",
                ReadingRole.Translation or ReadingRole.Byline or ReadingRole.Caption => "ReaderProse",
                ReadingRole.Title or ReadingRole.Heading => "ReaderTitle",
                _ => "ReaderInk"
            });
        if (Role == ReadingRole.Code)
        {
            var raw = Text ?? "";
            if (!TryAddTable(document, raw))
            {
                var code = new Paragraph { Margin = new Thickness(2, 4, 2, 5) };
                AddText(code, raw);
                document.Blocks.Add(code);
            }
            Document = document;
            return;
        }
        Paragraph? paragraph = null;
        Paragraph CurrentParagraph()
        {
            if (paragraph is not null) return paragraph;
            paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, (Role == ReadingRole.Default ? 14 : 3) * ReadingScale) };
            document.Blocks.Add(paragraph);
            return paragraph;
        }

        foreach (var part in MathTextParser.Parse(Text ?? string.Empty))
        {
            if (part.Kind == MathTextKind.Text)
            {
                var lines = part.Content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    if (index > 0)
                    {
                        if (lines[index].Length == 0 || lines[index - 1].Length == 0) paragraph = null;
                        else CurrentParagraph().Inlines.Add(new LineBreak());
                    }
                    if (lines[index].Length > 0) AddText(CurrentParagraph(), lines[index]);
                }
                continue;
            }

            var formula = CreateFormula(part);
            if (formula is null)
            {
                var fallback = new Run(part.Source) { ToolTip = "此公式暂无法排版，已保留完整 LaTeX" };
                fallback.SetResourceReference(TextElement.BackgroundProperty, "DangerSoftBrush");
                CurrentParagraph().Inlines.Add(fallback);
                continue;
            }
            var host = new Border
            {
                Child = formula,
                Background = Brushes.Transparent,
                Padding = new Thickness(2, 1, 2, 1)
            };
            _formulas.Add(host);
            if (EnableFormulaInteraction) AttachFormulaActions(host, part);
            formula.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
            // 预留文档视图内边距、公式块左右留白及像素取整余量。
            var availableWidth = Math.Max(160, ActualWidth > 0 ? ActualWidth - 32 : 300);
            if (part.Kind == MathTextKind.DisplayMath || formula.DesiredSize.Width > availableWidth)
            {
                // 宽卡片中适度收拢长公式；窄卡片保留可读字号并允许横向滚动。
                if (formula.DesiredSize.Width > availableWidth)
                {
                    var fit = Math.Max(0.75, availableWidth / formula.DesiredSize.Width);
                    formula.LayoutTransform = new ScaleTransform(fit, fit);
                }
                paragraph = null;
                host.Padding = new Thickness(10, 12, 10, 12);
                host.CornerRadius = new CornerRadius(8);
                host.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                host.Child = null;
                host.Child = new ScrollViewer
                {
                    Content = formula,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                document.Blocks.Add(new BlockUIContainer(host) { Margin = new Thickness(0, 4, 0, 16) });
            }
            else
            {
                CurrentParagraph().Inlines.Add(new InlineUIContainer(host)
                {
                    BaselineAlignment = BaselineAlignment.Center
                });
            }
        }
        Document = document;
    }

    private bool TryAddTable(FlowDocument document, string text)
    {
        if (!text.StartsWith('|')) return false;
        var lines = text.Split('\n');
        if (lines.Length is < 3 or > 180 || !lines[1].StartsWith('|') ||
            !lines[1].All(c => c is '|' or '-' or ':' or ' ' or '\r')) return false;
        var cells = lines.Where((_, i) => i != 1)
            .Select(line => line.Trim().Trim('|').Split('|')).ToArray();
        if (cells[0].Length is < 2 or > 10 || cells.Any(row => row.Length != cells[0].Length))
            return false;
        var table = new Table { CellSpacing = 0, FontFamily = ReadingFontFamily, Margin = new Thickness(1,3,1,6) };
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        for (var i = 0; i < cells.Length; i++)
        {
            var row = new TableRow();
            group.Rows.Add(row);
            foreach (var part in cells[i])
            {
                var paragraph = new Paragraph { Margin = new Thickness(0) };
                AddText(paragraph, part.Trim());
                var cell = new TableCell(paragraph)
                {
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(9, 5, 9, 5),
                    FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal
                };
                cell.SetResourceReference(TableCell.BorderBrushProperty, "ReaderLine");
                if (i == 0) cell.SetResourceReference(TextElement.BackgroundProperty, "ReaderField");
                row.Cells.Add(cell);
            }
        }
        document.Blocks.Add(table);
        return true;
    }

    private void AttachFormulaActions(FrameworkElement host, MathTextPart part)
    {
        host.Cursor = Cursors.Hand;
        host.ToolTip = "双击放大 · 右键复制此公式";
        AutomationProperties.SetName(host, "公式：" + part.Source);
        var menu = new ContextMenu { MaxWidth = 640 };
        menu.SetResourceReference(StyleProperty, "FormulaPreviewMenuStyle");
        menu.SetResourceReference(BackgroundProperty, "SurfaceElevatedBrush");
        menu.SetResourceReference(ForegroundProperty, "TextBrush");
        MathTextView? preview = null;
        var previewScroll = new ScrollViewer
        {
            MaxHeight = 300,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var previewItem = new MenuItem
        {
            Header = previewScroll,
            StaysOpenOnClick = true
        };
        var copy = new MenuItem { Header = "复制这条公式", ToolTip = "保留完整 LaTeX 和公式分隔符" };
        copy.Click += (_, _) => FormulaCopyRequested?.Invoke(part.Source);
        menu.Items.Add(new MenuItem { Header = "公式细读", IsEnabled = false });
        menu.Items.Add(previewItem);
        menu.Items.Add(new Separator { Style = new Style(typeof(Separator)) });
        menu.Items.Add(copy);
        host.ContextMenu = menu;
        _formulaMenus.Add(menu);
        menu.Opened += (_, _) =>
        {
            if (preview is null)
            {
                preview = new MathTextView
                {
                    EnableFormulaInteraction = false,
                    ReadingScale = 1.6,
                    Text = "$$" + part.Content + "$$",
                    Width = 480
                };
                previewScroll.Content = preview;
            }
            // 预览宽度跟随所在显示器，避免在小屏幕上横向溢出。
            var point = host.PointToScreen(new System.Windows.Point());
            var work = WindowPlacementService.ResolveWorkAreaSizeInDips(
                new LightTranslate.Core.Geometry.ScreenPoint(point.X, point.Y));
            preview.Width = Math.Max(180, Math.Min(480, work.Width > 0 ? work.Width * 0.75 : 480));
            previewScroll.MaxHeight = Math.Max(120, Math.Min(300, work.Height > 0 ? work.Height * 0.6 : 300));
        };
        host.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount != 2) return;
            menu.PlacementTarget = host;
            menu.IsOpen = true;
            e.Handled = true;
        };
    }

    internal static bool SafeToRender(string latex)
    {
        if (latex.Length > 8000 || latex.Count(c => c == '\\') > 256) return false;
        var depth = 0;
        foreach (var c in latex)
        {
            if (c == '{' && ++depth > 64) return false;
            if (c == '}') depth--;
        }
        return true;
    }

    private FrameworkElement? CreateFormula(MathTextPart part)
    {
        // 在阅读和导出时复用相同的深度、控制序列及长度上限。
        if (!SafeToRender(part.Content) || RenderedFormulaCount >= 100)
        {
            FallbackFormulaCount++;
            return null;
        }
        try
        {
            var prepared = LatexRenderPolicy.Prepare(part.Content);
            if (MathFontFormulaView.IsRequired(prepared))
            {
                var bold = new MathFontFormulaView(prepared, (part.Kind == MathTextKind.DisplayMath ? 21 : 16) * ReadingScale)
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                AutomationProperties.SetName(bold, part.Source);
                RenderedFormulaCount++;
                return bold;
            }
            var control = new FormulaControl
            {
                Scale = (part.Kind == MathTextKind.DisplayMath ? 21 : 16) * ReadingScale,
                SystemTextFontName = SystemFontFor(prepared),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            control.SetResourceReference(ForegroundProperty, "TextBrush");
            control.Formula = prepared;
            AutomationProperties.SetName(control, part.Source);
            if (!control.HasError)
            {
                RenderedFormulaCount++;
                return control;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 不让不支持的公式中断整段译文显示。
        }
        FallbackFormulaCount++;
        return null;
    }
}
