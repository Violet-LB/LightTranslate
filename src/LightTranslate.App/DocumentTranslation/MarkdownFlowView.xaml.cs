using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Text;
using FontFamily = System.Windows.Media.FontFamily;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

/// <summary>
/// Markdown 流式对照视图。Markdown 没有版面坐标，所以按块的阅读顺序排版：
/// 可翻译的块左原文右译文，表格/代码/图片/公式整行原样显示、只标注不翻译的原因。
/// </summary>
public partial class MarkdownFlowView : UserControl
{
    private readonly ObservableCollection<MarkdownFlowItem> _items = [];
    private readonly Dictionary<string, MarkdownFlowItem> _index = new(StringComparer.Ordinal);
    private string _directory = string.Empty;
    private DocumentViewMode _mode = DocumentViewMode.SideBySide;
    private double _readingScale = 1;

    /// <summary>创建流式对照视图。</summary>
    public MarkdownFlowView()
    {
        InitializeComponent();
        FlowList.ItemsSource = _items;
    }

    /// <summary>滚动视口。</summary>
    internal ScrollViewer Viewport => FlowScroll;

    /// <summary>重试此段。</summary>
    internal event Action<DocumentBlock>? RetryRequested;

    /// <summary>切换到新文档：清空列表并记住 Markdown 所在目录（图片相对路径要用）。</summary>
    internal void Reset(string directory)
    {
        _directory = directory;
        _items.Clear();
        _index.Clear();
    }

    /// <summary>切换视图档位（左右对照 / 只看译文 / 只看原文）。</summary>
    internal void SetMode(DocumentViewMode mode)
    {
        _mode = mode;
        foreach (var item in _items)
        {
            item.Mode = mode;
        }
    }

    /// <summary>缩放档位，直接作用于正文字号。</summary>
    internal void SetReadingScale(double scale)
    {
        _readingScale = Math.Clamp(scale, 0.5, 3);
        foreach (var item in _items)
        {
            item.ReadingScale = _readingScale;
        }
    }

    /// <summary>按块 id 就地更新（已存在的更新，新的按阅读顺序插入），不重建列表。</summary>
    internal void UpdateBlocks(IEnumerable<DocumentBlock> blocks)
    {
        foreach (var block in blocks)
        {
            if (_index.TryGetValue(block.Id, out var existing))
            {
                existing.Apply(block);
                continue;
            }

            var item = new MarkdownFlowItem(block, _directory)
            {
                Mode = _mode,
                ReadingScale = _readingScale
            };
            _index[block.Id] = item;
            _items.Insert(FindInsertIndex(block.ReadingOrder), item);
        }
    }

    private int FindInsertIndex(int readingOrder)
    {
        for (var index = _items.Count - 1; index >= 0; index--)
        {
            if (_items[index].Block.ReadingOrder <= readingOrder)
            {
                return index + 1;
            }
        }

        return 0;
    }

    private void RetryButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MarkdownFlowItem item })
        {
            RetryRequested?.Invoke(item.Block);
        }
    }

    /// <summary>流式列表里的一行（一个文档块）。属性变化统一按"全部失效"通知。</summary>
    public sealed class MarkdownFlowItem : INotifyPropertyChanged
    {
        private static readonly FontFamily FlowFontFamily = new("Microsoft YaHei UI");

        private static readonly FontFamily MonoFontFamily = new("Consolas, Microsoft YaHei UI");

        private static readonly PropertyChangedEventArgs AllPropertiesChanged = new(string.Empty);

        private readonly string _directory;
        private DocumentViewMode _mode = DocumentViewMode.SideBySide;
        private double _readingScale = 1;
        private bool _imageTried;

        internal MarkdownFlowItem(DocumentBlock block, string directory)
        {
            _directory = directory;
            Block = block;
            Refresh();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public DocumentBlock Block { get; private set; }

        public string KindLabel { get; private set; } = string.Empty;

        public string SourceText { get; private set; } = string.Empty;

        public string TranslationText { get; private set; } = string.Empty;

        public string RawText { get; private set; } = string.Empty;

        public string StatusText { get; private set; } = string.Empty;

        public ImageSource? Image { get; private set; }

        public bool IsFailed { get; private set; }

        public bool HasFormula { get; private set; }

        public double TextFontSize { get; private set; } = 13.5;

        public double LabelFontSize { get; private set; } = 11;
        public double TextLineHeight => TextFontSize * 1.7;
        public double SourceSize => TextFontSize * 1.08;
        public GridLength SourceWidth => SourceVisibility == Visibility.Visible ? new(1, GridUnitType.Star) : new(0);
        public GridLength TargetWidth => TranslationVisibility == Visibility.Visible ? new(1, GridUnitType.Star) : new(0);
        public GridLength Gutter => _mode == DocumentViewMode.SideBySide ? new(32) : new(0);
        public double ColumnLimit => _mode == DocumentViewMode.SideBySide ? 1680 : 860;
        public Visibility SourceFormula { get; private set; }
        public Visibility SourcePlain => SourceFormula == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        public Visibility DisplayFormula { get; private set; } = Visibility.Collapsed;
        public string DisplayText => DisplayFormula == Visibility.Visible ? SourceText : "";
        public string TargetHeading => Block.Status == DocumentBlockStatus.Done && !string.IsNullOrWhiteSpace(Block.Translation)
            ? "译文" : "译文待完成 · 暂显原文";

        public double MathReadingScale { get; private set; } = 1;

        public FontWeight TextWeight { get; private set; } = FontWeights.Normal;

        public FontFamily TextFontFamily { get; private set; } = FlowFontFamily;

        public Visibility WideVisibility { get; private set; } = Visibility.Collapsed;

        public Visibility NarrowVisibility { get; private set; } = Visibility.Visible;

        public Visibility SourceVisibility { get; private set; } = Visibility.Visible;

        public Visibility TranslationVisibility { get; private set; } = Visibility.Visible;

        public Visibility FormulaVisibility { get; private set; } = Visibility.Collapsed;

        public Visibility PlainVisibility { get; private set; } = Visibility.Visible;

        public Visibility StatusVisibility { get; private set; } = Visibility.Collapsed;

        public Visibility RetryVisibility { get; private set; } = Visibility.Collapsed;

        public Visibility ImageVisibility { get; private set; } = Visibility.Collapsed;

        public Visibility RawVisibility { get; private set; } = Visibility.Collapsed;
        public Visibility TableVisibility { get; private set; } = Visibility.Collapsed;
        public string TableText => Block.Kind == DocumentBlockKind.Table ? Block.Text : string.Empty;

        internal DocumentViewMode Mode
        {
            get => _mode;
            set
            {
                if (_mode == value)
                {
                    return;
                }

                _mode = value;
                Refresh();
            }
        }

        internal double ReadingScale
        {
            get => _readingScale;
            set
            {
                var clamped = Math.Clamp(value, 0.5, 3);
                if (Math.Abs(_readingScale - clamped) < 0.001)
                {
                    return;
                }

                _readingScale = clamped;
                Refresh();
            }
        }

        internal void Apply(DocumentBlock block)
        {
            Block = block;
            Refresh();
        }

        private void Refresh()
        {
            var block = Block;
            var skipped = DocumentBlockClassifier.IsSkipped(block.Kind);
            var heading = block.Kind is DocumentBlockKind.Title or DocumentBlockKind.Heading;
            var translation = block.Translation ?? string.Empty;
            var translated = block.Status == DocumentBlockStatus.Done && translation.Length > 0;
            var showSource = _mode != DocumentViewMode.TranslationOnly;
            var showTranslation = _mode != DocumentViewMode.SourceOnly;

            if (!_imageTried)
            {
                _imageTried = true;
                Image = skipped ? TryLoadImage(block.Text) : null;
            }

            KindLabel = DescribeKind(block.Kind);
            SourceText = block.Text;
            TranslationText = translated ? translation : block.Text;
            RawText = block.Text;
            StatusText = DescribeStatus(block, translated);
            IsFailed = block.Status == DocumentBlockStatus.Failed;
            static bool MathIn(string text) => text.IndexOfAny(['$', '\\', (char)96, '~']) >= 0 &&
                MathTextParser.ParseForDisplay(text).Any(p => p.Kind != MathTextKind.Text);
            var sourceMath = MathIn(SourceText);
            SourceFormula = sourceMath ? Visibility.Visible : Visibility.Collapsed;
            HasFormula = translated ? MathIn(translation) : sourceMath;
            TextFontSize = (heading ? 19 : 15.5) * _readingScale;
            LabelFontSize = Math.Clamp(12 * _readingScale, 11, 15);
            MathReadingScale = Math.Clamp(_readingScale, 0.8, 2);
            TextWeight = heading ? FontWeights.SemiBold : FontWeights.Normal;
            TextFontFamily = block.Style.Monospace ? MonoFontFamily : FlowFontFamily;
            WideVisibility = skipped ? Visibility.Visible : Visibility.Collapsed;
            NarrowVisibility = skipped ? Visibility.Collapsed : Visibility.Visible;
            ImageVisibility = Image is null ? Visibility.Collapsed : Visibility.Visible;
            var table = block.Kind == DocumentBlockKind.Table;
            TableVisibility = table ? Visibility.Visible : Visibility.Collapsed;
            var equation = skipped && block.Kind == DocumentBlockKind.Formula && sourceMath;
            DisplayFormula = equation ? Visibility.Visible : Visibility.Collapsed;
            RawVisibility = skipped && !table && !equation && Image is null ? Visibility.Visible : Visibility.Collapsed;
            SourceVisibility = showSource ? Visibility.Visible : Visibility.Collapsed;
            TranslationVisibility = showTranslation ? Visibility.Visible : Visibility.Collapsed;
            FormulaVisibility = HasFormula ? Visibility.Visible : Visibility.Collapsed;
            PlainVisibility = HasFormula ? Visibility.Collapsed : Visibility.Visible;
            StatusVisibility = StatusText.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            RetryVisibility = IsFailed ? Visibility.Visible : Visibility.Collapsed;
            PropertyChanged?.Invoke(this, AllPropertiesChanged);
        }

        private static string DescribeKind(DocumentBlockKind kind) => kind switch
        {
            DocumentBlockKind.Title => "标题",
            DocumentBlockKind.Heading => "小标题",
            DocumentBlockKind.ListItem => "列表",
            DocumentBlockKind.Quote => "引用",
            DocumentBlockKind.FigureCaption => "图注",
            DocumentBlockKind.TableCaption => "表注",
            DocumentBlockKind.TableNote => "表说明",
            DocumentBlockKind.Table => "表格",
            DocumentBlockKind.Figure => "图片",
            DocumentBlockKind.Reference => "参考文献",
            DocumentBlockKind.Code => "代码",
            DocumentBlockKind.Formula => "公式",
            _ => "正文"
        };

        private static string DescribeStatus(DocumentBlock block, bool translated) =>
            block.Status switch
            {
                DocumentBlockStatus.Skipped => string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.SkippedFormat,
                    block.SkipReason.Length > 0
                        ? block.SkipReason
                        : DocumentTranslationStrings.SkippedFallback),
                DocumentBlockStatus.Translating => DocumentTranslationStrings.MarkdownTranslating,
                DocumentBlockStatus.Failed => string.Format(
                    CultureInfo.CurrentCulture,
                    DocumentTranslationStrings.FailureFormat,
                    block.FailureMessage.Length > 0
                        ? block.FailureMessage
                        : DocumentTranslationStrings.FailureFallback),
                DocumentBlockStatus.Done => translated
                    ? string.Empty
                    : DocumentTranslationStrings.MarkdownNoTranslation,
                _ => DocumentTranslationStrings.MarkdownWaiting
            };

        /// <summary>把 <c>![alt](path)</c> 指向的本地图片读进来；远程图片不下载。</summary>
        private ImageSource? TryLoadImage(string text)
        {
            var trimmed = (text ?? string.Empty).Trim();
            if (!trimmed.StartsWith("![", StringComparison.Ordinal))
            {
                return null;
            }

            var close = trimmed.IndexOf("](", StringComparison.Ordinal);
            if (close < 0 || !trimmed.EndsWith(')'))
            {
                return null;
            }

            var target = trimmed[(close + 2)..^1].Trim();
            if (target.Length == 0 ||
                target.StartsWith("http", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            try
            {
                return ReadingIllustration.ReadFigure(_directory, trimmed);
            }
            catch (Exception)
            {
                // 图片损坏或格式不受支持时退回显示 Markdown 源码。
                return null;
            }
        }
    }
}
