using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LightTranslate.Core.Text;
using LightTranslate.Core.Translation;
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
    private readonly List<(TextElement Element, int Start, int Length)> _sourceRanges = [];
    private FlowDocument? _mappedDocument;
    private double _renderedWidth;
    private bool _reflowPending;
    public bool EnableFormulaInteraction { get; set; } = true;
    public event Action<string>? FormulaCopyRequested;
    internal event Action<string>? SelectionCopyRequested;
    internal IReadOnlyList<FrameworkElement> FormulaElements => _formulas;

    public MathTextView()
    {
        IsReadOnly = true;
        IsUndoEnabled = false;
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
        CommandManager.AddPreviewExecutedHandler(this, CopyWithMath);
        SizeChanged += (_, _) =>
        {
            if (_formulas.Count == 0 || _reflowPending || Math.Abs(ActualWidth - _renderedWidth) < 12) return;
            _reflowPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                _reflowPending = false;
                if (IsVisible && _formulas.Count > 0 && Math.Abs(ActualWidth - _renderedWidth) >= 12) RenderText();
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
        new PropertyMetadata(string.Empty, (owner, change) =>
        {
            var view = (MathTextView)owner;
            if (!view.AppendStream(change.OldValue as string, change.NewValue as string)) view.RenderText();
        }));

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

    // WPF 的 TextRange.Text 会省略嵌入控件。用显示元素对应的原文区间恢复选中的公式及分隔符。
    internal string SelectedSource
    {
        get
        {
            if (Selection.IsEmpty) return "";
            if (_formulas.Count == 0 || _mappedDocument != Document) return Selection.Text;
            var start = Selection.Start;
            var end = Selection.End;
            if (start.CompareTo(Document.ContentStart) <= 0 && end.CompareTo(Document.ContentEnd) >= 0)
                return Text;
            int? first = null;
            var last = 0;
            foreach (var (element, position, length) in _sourceRanges)
            {
                if (element.ContentEnd.CompareTo(start) <= 0) continue;
                if (element.ContentStart.CompareTo(end) >= 0) break;
                var from = element is Run && start.CompareTo(element.ContentStart) > 0
                    ? Math.Clamp(element.ContentStart.GetOffsetToPosition(start), 0, length) : 0;
                var to = element is Run && end.CompareTo(element.ContentEnd) < 0
                    ? Math.Clamp(element.ContentStart.GetOffsetToPosition(end), 0, length) : length;
                first ??= position + from;
                last = position + to;
            }
            return first is int index && last >= index && last <= Text.Length ? Text[index..last] : Selection.Text;
        }
    }

    private async void CopyWithMath(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Command != ApplicationCommands.Copy || Selection.IsEmpty || _formulas.Count == 0) return;
        var selected = SelectedSource;
        if (selected.Length == 0) return;
        e.Handled = true;
        if (SelectionCopyRequested is { } copy) copy(selected);
        else
        {
            var document = Document;
            await PlainTextCopy.WriteAsync(selected, () => IsVisible && Document == document);
        }
    }

    private void AddText(Paragraph paragraph, string text, int offset = -1)
    {
        void Append(int from, int length, bool highlighted = false)
        {
            var run = new Run(text.Substring(from, length));
            if (highlighted) run.SetResourceReference(TextElement.BackgroundProperty, "ReaderMark");
            paragraph.Inlines.Add(run);
            if (offset >= 0) _sourceRanges.Add((run, offset + from, length));
        }
        var term = Highlight;
        var start = 0;
        if (!string.IsNullOrWhiteSpace(term))
        {
            for (var count = 0; count < 250; count++)
            {
                var found = text.IndexOf(term, start, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                if (found > start) Append(start, found - start);
                Append(found, term.Length, true);
                start = found + term.Length;
            }
        }
        if (start < text.Length) Append(start, text.Length - start);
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
        latex.IndexOfAny(['ℂ', 'ℍ', 'ℕ', 'ℙ', 'ℚ', 'ℝ', 'ℤ', '⋮', '⋱', '⋰', '↦', '≔', '⟹', '⟸', '⟺', '⟵', '⟶', '⟷']) >= 0
            ? "Cambria Math" : "Microsoft YaHei UI";

    private void RenderText()
    {
        _mappedDocument = null;
        _sourceRanges.Clear();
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
        var parts = MathTextParser.ParseForDisplay(Text ?? string.Empty);
        AppendParts(document, parts, 0, 0, null);
        Document = document;
        _mappedDocument = document;
    }

    // 增量输出时只重排最后一条完整公式之后的文字。先比较所有已显示公式的边界，
    // 遇到补全围栏、货币符号歧义、重译或分隔符变化，仍从完整源码重新排版。
    private bool AppendStream(string? prior, string? value)
    {
        if (prior == null || value == null || value.Length <= prior.Length ||
            _formulas.Count == 0 || _mappedDocument != Document || FallbackFormulaCount > 0 ||
            !string.IsNullOrEmpty(Highlight) || Role == ReadingRole.Code ||
            Math.Abs(ActualWidth - _renderedWidth) >= 12 || !value.StartsWith(prior, StringComparison.Ordinal))
            return false;
        var parts = MathTextParser.ParseForDisplay(value);
        var offset = 0;
        var through = 0;
        var range = -1;
        for (var i = 0; i < _formulas.Count; i++)
        {
            while (++range < _sourceRanges.Count && _sourceRanges[range].Element is Run) { }
            if (range >= _sourceRanges.Count) return false;
            while (through < parts.Count && parts[through].Kind == MathTextKind.Text)
                offset += parts[through++].Source.Length;
            if (through >= parts.Count || _sourceRanges[range].Start != offset ||
                _sourceRanges[range].Length != parts[through].Source.Length) return false;
            offset += parts[through++].Source.Length;
        }
        var retained = _sourceRanges[range].Element;
        var paragraph = retained.Parent as Paragraph;
        var block = retained as Block ?? paragraph;
        if (block == null || block.Parent != Document ||
            paragraph != null && retained is not InlineUIContainer) return false;
        BeginChange();
        try
        {
            _mappedDocument = null;
            while (Document.Blocks.LastBlock is { } tail && tail != block) Document.Blocks.Remove(tail);
            if (paragraph != null)
                while (paragraph.Inlines.LastInline is { } end && end != retained) paragraph.Inlines.Remove(end);
            _sourceRanges.RemoveRange(range + 1, _sourceRanges.Count - range - 1);
            AppendParts(Document, parts, through, offset, paragraph);
            _mappedDocument = Document;
            return true;
        }
        finally { EndChange(); }
    }

    private void AppendParts(FlowDocument document, IReadOnlyList<MathTextPart> parts, int indexOfFirst, int offset,
        Paragraph? paragraph)
    {
        Paragraph CurrentParagraph()
        {
            if (paragraph is not null) return paragraph;
            paragraph = new Paragraph { Margin = new Thickness(0, 2, 0, (Role == ReadingRole.Default ? 14 : 3) * ReadingScale) };
            document.Blocks.Add(paragraph);
            return paragraph;
        }

        var track = parts.Any(p => p.Kind != MathTextKind.Text);
        for (var partIndex = indexOfFirst; partIndex < parts.Count; partIndex++)
        {
            var part = parts[partIndex];
            var position = offset;
            offset += part.Source.Length;
            if (part.Kind == MathTextKind.Text)
            {
                var lines = part.Content.Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    var line = lines[index].AsSpan().TrimEnd('\r');
                    if (index > 0)
                    {
                        if (line.IsEmpty || lines[index - 1] is "" or "\r") paragraph = null;
                        else CurrentParagraph().Inlines.Add(new LineBreak());
                    }
                    if (!line.IsEmpty) AddText(CurrentParagraph(), lines[index][..line.Length], track ? position : -1);
                    position += lines[index].Length + 1;
                }
                continue;
            }

            var formula = CreateFormula(part);
            if (formula is null)
            {
                var fallback = new Run(part.Source) { ToolTip = "此公式暂无法排版，已保留完整 LaTeX" };
                fallback.SetResourceReference(TextElement.BackgroundProperty, "DangerSoftBrush");
                CurrentParagraph().Inlines.Add(fallback);
                _sourceRanges.Add((fallback, position, part.Source.Length));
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
            var availableWidth = Math.Max(64, ActualWidth > 0 ? ActualWidth - 32 : 300);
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
                var block = new BlockUIContainer(host) { Margin = new Thickness(0, 4, 0, Role == ReadingRole.Translation ? 9 : 16) };
                document.Blocks.Add(block);
                _sourceRanges.Add((block, position, part.Source.Length));
            }
            else
            {
                var inline = new InlineUIContainer(host)
                {
                    BaselineAlignment = BaselineAlignment.Center
                };
                CurrentParagraph().Inlines.Add(inline);
                _sourceRanges.Add((inline, position, part.Source.Length));
            }
        }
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
        copy.Click += async (_, _) =>
        {
            if (FormulaCopyRequested is { } request) request(part.Source);
            else await PlainTextCopy.WriteAsync(part.Source, () => IsVisible && _formulas.Contains(host));
        };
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
        for (var i = 0; i < latex.Length; i++)
        {
            var c = latex[i];
            if (c == '\\' && i + 1 < latex.Length && latex[i + 1] is '{' or '}' or '\\')
            {
                i++;
                continue;
            }
            if (c == '{' && ++depth > 64) return false;
            if (c == '}' && --depth < 0) return false;
        }
        return depth == 0;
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
            var scale = (part.Kind == MathTextKind.DisplayMath ? 21 : 16) * ReadingScale;
            var control = new MathFontFormulaView(prepared, scale)
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(control, part.Source);
            RenderedFormulaCount++;
            return control;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // 不让不支持的公式中断整段译文显示。
        }
        FallbackFormulaCount++;
        return null;
    }
}
