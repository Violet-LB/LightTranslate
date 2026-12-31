using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using DataFormats = System.Windows.DataFormats;
using MessageBox = System.Windows.MessageBox;
using Clipboard = System.Windows.Clipboard;

namespace LightTranslate.App;

public partial class ReadingWindow : Window
{
    private readonly ReadingServices _services;
    internal event Action<IReadOnlyList<GlossaryEntry>>? PublishTerms;
    private readonly DispatcherTimer _findTimer;
    private readonly List<GlossaryEntry> _terms = [];
    private readonly Stack<Place> _back = [], _forward = [];
    private ReadingSnapshot? _snapshot;
    private IReadOnlyList<ReadingParagraph> _rows = [];
    private ReaderLink[] _matches = [];
    private DocumentViewMode _mode;
    private ReadingFilter _filter;
    private double _scale = 1;
    private bool _loading;
    private bool _dirty;
    private bool _closing;
    private bool _sync;
    private bool _navigation = true;
    private bool _inspect = true;
    private bool _peek;
    private bool _focus;
    private bool _pdfAvailable;
    private string _filePath = "";
    private string _searchText = "";
    private bool _valueSearch;
    private string _selection = "";
    private CancellationTokenSource? _task;
    private ReadingParagraph? _asking;
    private bool _translating;

    internal ReadingWindow(ReadingServices services)
    {
        _services = services;
        InitializeComponent();
        PrepareNoteFilter();
        ConnectMargins();
        ConnectMethod();
        PictureDetail.Attach(Margins.PictureFrame, Margins.PicturePreview, Margins.Comment,
            () => $"第 {Margins.CurrentPage} 页　·　{Margins.Selected?.Label}", () => Margins.PicturePreview.Tag as byte[],
            Margins.NoteTools);
        PictureDetail.Attach(PageNotes.ImagePaper, PageNotes.Crop, PageNotes.Comment,
            () => $"第 {PageNotes.Active?.Page} 页　·　{PageNotes.Active?.DisplayLabel}", () => PageNotes.Active?.Image,
            PageNotes.NoteTools);
        if (LocalOnly)
        {
            Home.SelectionState.Visibility = Home.Preferences.Visibility = Visibility.Collapsed;
            Inspector.ShareTerms.Visibility = Inspector.Proofread.Visibility = Visibility.Collapsed;
            Inspector.Translate.Visibility = Inspector.QuestionTab.Visibility =
                Home.TranslateButton.Visibility = Home.OnlineTools.Visibility =
                SettingsButton.Visibility = TranslateMenu.Visibility = Visibility.Collapsed;
            Inspector.TabStrip.Columns = 3;
            Inspector.ReviewButtons.Columns = 1;
            LocalMode.Visibility = Home.LocalTools.Visibility = Visibility.Visible;
            Home.ReadButton.Content = "开始研读";
            Home.ReadButton.Style = (Style)FindResource("Action");
            Home.HomeHint.Text = "本地打开文档，批注、检索与导出。";
            Home.PrivacyHint.Text = "仅读取本地文档。需要翻译或提问时，请打开完整版轻译。";
            Home.ModelButton.IsHitTestVisible = false;
            Home.ModelButton.Focusable = false;
        }
        var area = SystemParameters.WorkArea;
        if (area.Width > 0 && area.Height > 0)
        {
            Width = Math.Max(MinWidth, Math.Min(Width, area.Width - 32));
            Height = Math.Max(MinHeight, Math.Min(Height, area.Height - 36));
        }
        _findTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(170)
        };
        _findTimer.Tick += (_, _) => RunSearch();
        Home.SetCoverPreference(services.CoverPreferencePath);
        Home.Requested += HomeAction;
        Ruler.Requested += index =>
        {
            if (_sync || _writing || _loading || Current?.Anchor.Index == index ||
                index < 0 || index >= _rows.Count || Home.Visibility == Visibility.Visible) return;
            Jump(_rows[index]);
        };
        ConnectNotebook();
        ConnectLibrary();
        Closed+=(_,_)=>ForgetNotebook();
        PagePreview.ReturnReader += ReturnReader;
        PadOpen.Visibility = Show(Library is not null);
        Inspector.Requested += InspectorAction;
        ConnectConcordance();
        Inspector.NoteChanged += () =>
        {
            SetDirty();
            if (_peer is not null) RenderPin();
            if (_filter == ReadingFilter.Notes || _searchText.Length > 0) RefreshLinks();
            RefreshCounts();
        };
        Inspector.TermRequested += TermAction;
        Inspector.CopyFormula += CopyFormula;
        Inspector.ValueRequested += value =>
        {
            ShowNavigation();
            FilterAll.IsChecked = true;
            Search.Text = value;
            _valueSearch = true;
            RunSearch();
            Notify($"找到 {_matches.Length} 段包含 {value}。按 F3 切换，固定一段可对照前后用法。");
        };
        PinSource.FormulaCopyRequested += CopyFormula;
        PinTranslation.FormulaCopyRequested += CopyFormula;
        PagePreview.Located += id =>
        {
            if (_originalOnly && !PagePreview.Paging) ReturnReader();
            Jump(_rows.FirstOrDefault(row => row.Block.Id == id));
        };
        Activated += (_, _) => RefreshSettings();
        RefreshSettings();
    }

    internal ReadingParagraph? Current => Paragraphs.SelectedItem as ReadingParagraph;
    internal bool Busy => _task is not null;
    public bool LocalOnly => _services.LocalOnly;
    internal bool HasDocument => _snapshot is not null;
    internal bool IsModified => _dirty;
    internal string SourcePath => _snapshot?.Layout.SourcePath ?? "";
    internal string FilePath => _filePath;

    internal void RefreshSettings()
    {
        var options = _services.Options();
        var configured = !string.IsNullOrWhiteSpace(options.ApiKey);
        Home.SetModelState(configured,LocalOnly,options.Model);
        Home.ModelLabel.Text = LocalOnly ? "离线模式" : configured ? options.Model : "配置翻译模型";
        Home.ModelHint.Text = LocalOnly ? "仅本机" : configured ? "当前翻译模型" : "尚未配置";
        Home.ModelDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,
            configured || LocalOnly ? "ReaderTeal" : "WarningBrush");
        var settings = _services.Settings();
        Home.ShowShortcuts(settings, _services.VocabularyCount());
        RefreshQuickDestination();
        RefreshInspector();
    }

    internal void SetCollectedCount(int count)
    {
        Home.ClipCount.Text = count.ToString("N0");
        Home.OpenCollected.Visibility = Show(count > 0 && !LocalOnly);
    }

    internal System.Windows.Controls.Button ResumeCurrent => Home.ContinueButton;

    private async void HomeAction(string action)
    {
        if (Busy) return;
        switch (action)
        {
            case "Help": ReadingGuideWindow.Open(this); break;
            case "Import": await PickLibraryFilesAsync(); break;
            case "Shelf": await ShowShelfAsync(false); break;
            case "Notebooks": await ShowShelfAsync(true); break;
            case "NewNotebook": await OpenPadAsync(null); break;
            case "ReviewTemplate": await OpenPadAsync(null, template: true); break;
            case "Matrix": await ShowMatrixAsync(); break;
            case "FindAction": ShowActions(); break;
            case "Continue": if (_snapshot is not null) ShowHome(false); break;
            case "Open": await PickFileAsync(); break;
            case "Resume": await PickFileAsync(true); break;
            case "SurfaceExample":
                if (CanReplace()) LoadSnapshot(SurfaceStudy.Example());
                break;
            case "Example":
                if (CanReplace()) LoadSnapshot(ReadingSnapshot.Example());
                break;
            case "MethodExample": await ShowMethodExampleAsync(); break;
            case "MarginExample": await ShowMarginExampleAsync(); break;
            case "NoteExample":
                var example = Path.Combine(AppContext.BaseDirectory, "examples", "Recall-example.pdf");
                var previous = _snapshot;
                await OpenAsync(example);
                if (!ReferenceEquals(previous, _snapshot) && SourcePath == example) SetWriting(true);
                break;
            case "Read":
            case "Translate":
                var text = Home.InputBox.Text.Trim();
                if (action=="Translate")
                {
                    if (!LocalOnly && string.IsNullOrWhiteSpace(_services.Options().ApiKey))
                    {
                        Home.SetInputInfo(text.Length==0 ? "本机阅读无需密钥。" : "输入已保留。完成设置后，点“翻译并研读”再发送。");
                        _services.LaunchTool("Settings");
                        return;
                    }
                    if (Core.Selection.QuickSelection.IsSensitive(text))
                    {
                        Home.SetInputInfo("片段可能含有凭据，未发送。请移除，或选择“本机阅读”。",true);
                        Home.InputBox.Focus();
                        return;
                    }
                }
                if (text.Length==0 || !CanReplace()) return;
                var pasted = ReadingSnapshot.FromText(text, "片段研读",
                    direction: Core.Selection.QuickSelection.Prepare(text)?.Direction ?? Core.Translation.TranslationDirection.EnglishToChinese);
                LoadSnapshot(pasted);
                // 空白 Markdown 标记等无法成段时，原窗口仍可能保留上一份文档。
                if (!ReferenceEquals(_snapshot, pasted)) return;
                Home.InputBox.Clear();
                if (action == "Translate") await TranslateAsync("Whole");
                break;
            default:
                _services.LaunchTool(action);
                break;
        }
    }

    private void ShowHome(bool home)
    {
        ExportComplete.Visibility = Visibility.Collapsed;
        Home.SetPage("Home");
        Home.Visibility = Show(home);
        Workspace.Visibility = ReaderTools.Visibility = Show(!home);
        if(home) Margins.Auto.IsChecked=false;
        if (home) Home.ContinueReading(_snapshot?.Layout.Title, (_dirty || _rows.Any(HasDraft)) && (!AutoEnabled || _needsCommit), CurrentItem?.Id);
        DocMeta.Visibility = Footer.Visibility = Show(!home);
        Ruler.Visibility = Show(!home && !_writing && _rows.Count > 1);
        Header.Visibility = Show(!home);
        if (home)
        {
            if (AutoEnabled && _needsCommit) _ = CommitAsync();
            else _ = ShowRecentAsync();
            DocTitle.Text = "研读台";
            Title = "轻译 · 研读台";
            RefreshSettings();
        }
        else
        {
            UpdateHeader();
            ApplyPanels();
        }
    }

    private sealed record PreparedReading(ReadingParagraph[] Rows, PaperLinks Connections);

    private static PreparedReading Prepare(ReadingSnapshot snapshot, CancellationToken token)
    {
        var visible = ReadingGuide.VisibleBlocks(snapshot.Layout);
        var anchors = ReadingGuide.Index(visible);
        var notes = snapshot.Notes.ToDictionary(n => n.BlockId);
        var revised = snapshot.Revised.ToHashSet(StringComparer.Ordinal);
        var flagged = snapshot.Flagged.ToHashSet(StringComparer.Ordinal);
        var rows = anchors.Select(a =>
        {
            token.ThrowIfCancellationRequested();
            var row = new ReadingParagraph(visible[a.Index], a, snapshot);
            if (notes.TryGetValue(a.Id, out var note)) row.SetNote(note);
            if (flagged.Contains(a.Id)) row.Mark(true);
            if (revised.Contains(a.Id)) row.Update(row.Block, snapshot.Glossary, true);
            return row;
        }).ToArray();
        return new PreparedReading(rows, new PaperLinks(visible, token));
    }

    internal void LoadSnapshot(ReadingSnapshot snapshot) =>
        ApplySnapshot(snapshot, Prepare(snapshot, default), "", false);

    private async Task IndexAsync(ReadingSnapshot snapshot, string file, bool pdfAvailable, CancellationToken token)
    {
        WorkingLabel.Text = "正在建立段落、图表和引文索引…";
        var prepared = await Task.Run(() => Prepare(snapshot, token), token);
        token.ThrowIfCancellationRequested();
        if (!_closing) ApplySnapshot(snapshot, prepared, file, pdfAvailable);
    }

    private void ApplySnapshot(ReadingSnapshot snapshot, PreparedReading prepared, string file, bool pdfAvailable)
    {
        if (prepared.Rows.Length == 0)
        {
            Notify("没有可供研读的段落。扫描件请检查本地 OCR，或使用版式对照翻译。", true);
            return;
        }
        _saveDelay.Stop();
        _revision++;
        _needsCommit = _contentPending = false;
        _libraryStatus = "";
        _session = Library is null ? null : new StudySession(Library,initialTopic:Home.Shelf.IsVisible ? Home.Shelf.ImportTopic : "");
        _tracked = !snapshot.IsExample && snapshot.Layout.SourcePath.Length > 0 &&
            !string.Equals(snapshot.Layout.SourcePath, TeachingPdf, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(snapshot.Layout.SourcePath, MethodExample.PathName, StringComparison.OrdinalIgnoreCase);
        _originalOnly = false;
        _sync = true;
        _findTimer.Stop();
        _back.Clear();
        _forward.Clear();
        HideReference();
        _notebookOrigin = null;
        ReturnNote.Visibility = Visibility.Collapsed;
        UpdateHistory();
        _selection = _searchText = Search.Text = "";
        _valueSearch = false;
        SelectionBar.Visibility = Visibility.Collapsed;
        _filePath = file;
        _savedWrite = LastWrite(file);
        _savedVersion = snapshot.Version;
        _dirty = file.Length == 0 && snapshot.Notes.Count > 0 && !snapshot.IsExample;
        _focus = _peek = false;
        _writing = false;
        _navigation = _inspect = true;
        _pdfAvailable = pdfAvailable;
        ResetMargins(snapshot);
        PagePreview.Clear();
        _snapshot = snapshot;
        Legacy.Visibility=Show(snapshot.Previous.Count>0);
        Legacy.Content=$"旧版记录 {snapshot.Previous.Count}";
        PageNotes.LoadNotes(snapshot.Annotations);
        PageNotesButton.Visibility = Show(snapshot.Layout.Kind == DocumentKind.Pdf);
        PagePreview.SetAnnotations(PageNotes.Annotations);
        ApplyAppearance(snapshot.Appearance);
        _mode = snapshot.Mode;
        _scale = Math.Clamp(snapshot.Scale, 0.8, 2);
        _terms.Clear();
        _terms.AddRange(snapshot.Glossary);
        _rows = prepared.Rows;
        NoteFilter.SelectedIndex = 0;
        Ruler.SetRows(_rows);
        BuildConnections(prepared.Connections, snapshot.PinnedBlockId);
        Paragraphs.ItemsSource = _rows;
        Paragraphs.SelectedItem = _rows.FirstOrDefault(r => r.Block.Id == snapshot.CurrentBlockId) ?? _rows[0];
        Inspector.ReviewTab.IsChecked = true;
        Inspector.SourceTerm.Clear();
        Inspector.TargetTerm.Clear();
        _filter = _rows.Any(r => r.Anchor.IsHeading) ? ReadingFilter.Outline : ReadingFilter.All;
        (_filter == ReadingFilter.Outline ? FilterOutline : FilterAll).IsChecked = true;
        (_mode == DocumentViewMode.SourceOnly ? ModeOriginal :
            _mode == DocumentViewMode.TranslationOnly ? ModeTranslation : BothModes).IsChecked = true;
        PeekButton.Visibility = Show(snapshot.Layout.Kind == DocumentKind.Pdf);
        _sync = false;
        ShowHome(false);
        RefreshDisplay();
        RefreshLinks();
        RefreshCounts();
        RefreshSelected();
        if (_marginMode) Margins.RestorePosition(snapshot.Appearance.PdfPosition);
        if (Current is { } selected && !_marginMode)
        {
            // 滚动到项目而非绝对像素，缩放与不同宽度窗口下位置仍能复原。
            Dispatcher.BeginInvoke(() =>
            {
                if (_snapshot != snapshot || Current != selected) return;
                if (_byId.TryGetValue(snapshot.ViewportBlockId, out var anchor))
                    Reveal(anchor, Math.Clamp(snapshot.ViewportFraction, 0, 1));
                else if (selected.Anchor.Index == 0 || (snapshot.IsExample && file.Length == 0))
                    Paragraphs.ScrollIntoView(_rows[0]);
                else Reveal(selected);
            }, DispatcherPriority.Loaded);
        }
        PlanSave(false);
        var unavailable = snapshot.Layout.Kind == DocumentKind.Pdf && !_pdfAvailable;
        Notify(unavailable ? "原 PDF 不可用，译文和笔记仍可查看。点“页边译注”关联同一份 PDF。" :
            snapshot.IsExample ? "教学示例 · 译文已预置。下方刻度对应章节，红点标出摘录。" :
            snapshot.Layout.Warnings.Count > 0 ? string.Join("  ", snapshot.Layout.Warnings) :
            LocalOnly ? "本机研读 · Ctrl+D 摘录，Ctrl+S 保存进度，F11 专注阅读。" :
            "已在本机打开 · 选择段落后按 Ctrl+Enter 翻译，Ctrl+D 摘录，F11 专注阅读。", unavailable);
    }

    internal ReadingSnapshot Snapshot()
    {
        var saved = _snapshot ?? throw new InvalidOperationException("请先打开文档。");
        var (first, fraction) = ViewAnchor();
        return saved with
        {
            Mode = _mode, Scale = _scale, Appearance = SavedAppearance(),
            LeftMargins = _leftMargins.Where(x=>x.Key!=_pendingArea?.Key).ToDictionary(),
            ExpandedMargins = _expandedMargins.Where(k=>k!=_pendingArea?.Key).ToArray(),
            MarginPositions = _marginPositions.Where(x=>x.Key!=_pendingArea?.Key).ToDictionary(),
            CurrentBlockId = Current?.Block.Id ?? "",
            PinnedBlockId = _pinned?.Block.Id ?? "",
            ViewportBlockId = first?.Block.Id ?? "",
            ViewportFraction = fraction,
            Layout = saved.Layout.WithBlocks(_rows.Select(row => row.Block)),
            Notes = _rows.Select(row => row.Note).OfType<ReadingNote>().ToArray(),
            Annotations = PageNotes.Annotations.ToArray(),
            Glossary = _terms.ToArray(),
            Flagged = _rows.Where(row => row.Flagged).Select(row => row.Block.Id).ToArray(),
            Revised = _rows.Where(row => row.IsRevised).Select(row => row.Block.Id).ToArray()
        };
    }

    private void UpdateHeader()
    {
        if (_snapshot is null || Home.Visibility == Visibility.Visible) return;
        var layout = _snapshot.Layout;
        var kind = layout.Kind == DocumentKind.Pdf ? $"PDF · {layout.PageCount} 页" :
            _snapshot.IsExample ? "教学示例" : layout.SourcePath.Length > 0 ? "Markdown" : "片段";
        var title = layout.Title;
        if (layout.Kind == DocumentKind.Pdf && layout.Title == Path.GetFileNameWithoutExtension(layout.SourcePath)
            && _rows.FirstOrDefault() is { Anchor.IsHeading: true, Anchor.Page: 1 } heading)
            title = heading.Block.Text;
        Title = title + " · 轻译研读台";
        DocTitle.Text = title;
        DocTitle.ToolTip = title;
        var saved = _libraryStatus.Length > 0 && AutoEnabled ? _libraryStatus :
            _dirty ? "修改未保存" : _filePath.Length > 0 ? "已保存" : "本地阅读";
        var translated = _rows.Count(r => r.HasTranslation);
        var pending = _rows.Count(r => r.CanTranslate);
        if (layout.Kind == DocumentKind.Pdf && !_pdfAvailable) kind += " · 待关联原件";
        DocMeta.Text = ActualWidth < 1040
            ? $"{kind}  ·  已译 {translated}/{pending}  ·  {saved}"
            : $"{kind}    ·    {_rows.Count} 段    ·    已译 {translated} / {pending}    ·    {saved}";
    }

    private long _contentVersion;

    private void SetDirty()
    {
        _contentVersion++;
        PlanSave(true);
        if (_dirty) return;
        _dirty = true;
        UpdateHeader();
    }

    private void Notify(string message, bool warning = false)
    {
        Status.Text = message;
        Status.ToolTip = message;
        Status.SetResourceReference(ForegroundProperty, warning ? "WarningBrush" : "ReaderSubtle");
        if (Home.Visibility == Visibility.Visible)
        {
            Footer.Visibility = Visibility.Visible;
            ReadPosition.Text = "";
            Prev.Visibility = Next.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateControls()
    {
        Margins.SetBusy(Busy,LocalOnly);
        RefreshQuickDestination();
        UpdateCorrectionButton();
        MethodButton.IsEnabled = MarginView.IsEnabled = !Busy;
        CompareButton.IsEnabled = Brand.IsEnabled = NewButton.IsEnabled = SaveButton.IsEnabled = ExportButton.IsEnabled = !Busy;
        ExportNotes.IsEnabled = !Busy && HasNotes;
        PageNotes.Feishu.IsEnabled = PageNotes.Export.IsEnabled = !Busy && HasNotes;
        TranslateMenu.Visibility = Show(!_translating && !_proofreading && _asking is null && !LocalOnly);
        StopButton.Content = _asking is not null ? "停止提问" : _proofreading ? "停止精校" : "停止翻译";
        StopButton.Visibility = Show(_translating || _asking is not null || _proofreading);
        RefreshFocusedTools();
        TranslateMenu.IsEnabled = !Busy;
        if (_writing) SetWritingHint();
        PadOpen.IsEnabled = PageNotes.ToMatrix.IsEnabled = PageNotes.CaptureToPad.IsEnabled = !Busy;
        SettingsButton.IsEnabled = !_loading;
        Home.IsEnabled = FindButton.IsEnabled = !Busy;
        RefreshInspector();
    }

    private void RefreshFocusedTools()
    {
        Margins.MarginTools.Margin=new Thickness(0,0,_focus ? 142 : 0,0);
        StopFocused.Visibility=Show(_focus && StopButton.Visibility==Visibility.Visible);
        StopFocused.Content=StopButton.Content+"　Esc";
    }

    private void ApplyPanels()
    {
        if (_snapshot is null || Home.Visibility == Visibility.Visible) return;
        var width = ActualWidth > 0 ? ActualWidth : Width;
        var narrow = width < 1070;
        if (!_pdfAvailable || _writing || _originalOnly || _peek) _marginMode=false;
        RefreshQuickDestination();
        if (!_marginMode && _pendingArea!=null) ClearRegion();
        UpdateCorrectionButton();
        if (!_marginMode && ReferenceDrawer.Parent==Workspace && ReferenceDrawer.IsVisible) HideReference();
        Margins.Visibility = Show(_marginMode);
        Prev.Content = _marginMode ? "上一页" : "上一段";
        Next.Content = _marginMode ? "下一页" : "下一段";
        MarginView.Visibility = Show(_snapshot.Layout.Kind == DocumentKind.Pdf);
        MarginLabel.Text = "页边译注";
        MarginView.Style=(Style)FindResource(_marginMode?"Soft":"Tool");
        Prev.ToolTip= _marginMode ? "Page Up" : "Alt+↑";
        Next.ToolTip= _marginMode ? "Page Down" : "Alt+↓";
        MarginView.ToolTip = !_pdfAvailable ? "关联原 PDF 后恢复页边译注  Ctrl+Shift+T" :
            _marginMode ? "回到段落阅读  Ctrl+Shift+T" : "在 PDF 原页旁点选或圈译  Ctrl+Shift+T";
        var peek = !_focus && _peek && _pdfAvailable;
        PageNotes.Visibility = Show(_writing);
        if (!peek || _writing) _originalOnly = false;
        ReadingPane.Visibility = Show(!_writing && !_originalOnly && !_marginMode);
        Grid.SetColumnSpan(PagePreview, _originalOnly ? 2 : 1);
        PagePreview.ExitOriginal.Visibility = Show(_originalOnly);
        OriginalView.Visibility = Show(_pdfAvailable && width >= 1000);
        PadLabel.Visibility = Show(width >= 1220);
        Ruler.Visibility = Show(!_writing && !_marginMode && _rows.Count > 1);
        Ruler.Width = Math.Clamp(width * .18, 132, 346);
        if (!_writing && !Busy)
        {
            CompareButton.IsEnabled = true;
            TranslateMenu.Visibility = Show(!LocalOnly);
        }
        var tools = !_focus && _inspect && !peek && !_writing && !_marginMode;
        var nav = _marginMode ? _marginNav && !_focus : !_focus && _navigation && !peek && (!tools || !narrow);
        Navigation.Visibility = Show(nav);
        NavigationWidth.Width = new GridLength(nav ? Math.Min(_navSize ?? (width > 1280 ? 225 : 205), width * .275) : 0);
        Inspector.Visibility = Show(tools);
        ToolsWidth.Width = new GridLength(tools ? Math.Min(_inspectorSize ?? (width > 1280 ? 298 : 280), Math.Max(278, width * .3)) : 0);
        Header.Visibility = Show(!_focus);
        RefreshFocusedTools();
        PlaceReaderTools(width);
        BrandText.Visibility = Show(width >= 1320);
        DirectNotes.Visibility = Show(!nav && !_writing && !_marginMode && _snapshot.Layout.Kind == DocumentKind.Pdf);
        CompareButton.Visibility = Show(!_writing);
        PagePreview.Visibility = Show(peek);
        PaperWidth.Width = new GridLength(peek ? 0.97 : 0, GridUnitType.Star);
        ToggleTools.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, tools ? "ReaderAccent" : "ReaderSubtle");
        ToggleNavigation.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, nav ? "ReaderAccent" : "ReaderSubtle");
        PeekButton.Content = !_pdfAvailable ? "关联原件" : peek ? "收起" : "原页";
        PeekButton.ToolTip = !_pdfAvailable ? "选择移位前的同一份 PDF，校验内容后恢复原页" : "查看对应原页  Ctrl+P";
        AdjustReadingToolbar(ReadingPane.ActualWidth);
        if (_marginMode) DrawMarginPage(false);
        if (peek && Current is { } row && (!_writing || PagePreview.CurrentPage == 0))
            PagePreview.Select(_services.Renderer, _snapshot.Layout, row.Block);
    }

    private void ShowNavigation()
    {
        if(_marginMode) _marginNav=true;
        _writing = false;
        _navigation = true;
        if (ActualWidth < 1070) _inspect = false;
        _focus = _peek = false;
        ApplyPanels();
    }

    private void ShowInspector()
    {
        _marginMode=false;
        _writing = false;
        _focus = _peek = false;
        _inspect = true;
        ApplyPanels();
    }

    private void ToggleNavigation_Click(object sender, RoutedEventArgs e)
    {
        if (Navigation.Visibility != Visibility.Visible) { ShowNavigation(); return; }
        _navigation = false;
        ApplyPanels();
    }

    private void ToggleTools_Click(object sender, RoutedEventArgs e)
    {
        if (Inspector.Visibility != Visibility.Visible) { ShowInspector(); return; }
        _inspect = false;
        ApplyPanels();
    }

    private async void Peek_Click(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.Layout.Kind != DocumentKind.Pdf) return;
        if (!_pdfAvailable)
        {
            await PickOriginalAsync(openMargins: false);
            return;
        }
        _writing = _marginMode = false;
        _focus = false;
        _peek = !_peek;
        ApplyPanels();
        Notify(_peek ? "选择右侧段落可定位到左侧原页。点击原页可回到对应段落。" : "已收起原页。");
    }

    private void Focus_Click(object sender, RoutedEventArgs e)
    {
        _writing = false;
        _focus = !_focus;
        ApplyPanels();
        Notify(_focus ? "专注阅读 · 按 Esc 或 F11 返回。选中段落可翻译或摘录。" : "已恢复研读工具。");
    }

    private void RefreshDisplay()
    {
        foreach (var row in _rows) row.SetDisplay(_mode, _scale, _searchText, _appearance, _valueSearch);
        PlanSave(false);
        ScaleValue.Content = $"{Math.Round(_scale * 100)}%  ⌄";
        ScaleDown.IsEnabled = _scale > 0.8;
        ScaleUp.IsEnabled = _scale < 2;
    }

    private System.Windows.Controls.RadioButton BothModes => _appearance.Parallel ? ModeParallel : ModeDual;

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_sync || sender is not FrameworkElement { Tag: string mode } ||
            !Enum.TryParse<DocumentViewMode>(mode, out _mode)) return;
        if (_mode == DocumentViewMode.SideBySide)
            _appearance = _appearance with { Parallel = sender == ModeParallel };
        RefreshDisplay();
        if (Current is not null) Reveal(Current);
        if (sender == ModeParallel && ReadingPane.ActualWidth < 710) Notify("当前栏宽不足，已保留上下对照。按 F11 进入宽屏并排研读。");
    }

    private void Scale_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string value })
            Scale(int.Parse(value, CultureInfo.InvariantCulture));
    }

    private void Scale(int direction)
    {
        var anchor = ViewAnchor();
        _scale = direction == 0 ? 1 : Math.Clamp(Math.Round(_scale + direction * 0.1, 1), 0.8, 2);
        RefreshDisplay();
        if (anchor.Row is not null) Reveal(anchor.Row, anchor.Fraction);
    }

    private double? _navSize, _inspectorSize;
    private void ResizeNavigation(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        _navSize = Math.Clamp(NavigationWidth.ActualWidth + e.HorizontalChange, 204, Math.Max(204, ActualWidth * .275));
        ApplyPanels();
    }
    private void ResizeInspector(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e)
    {
        _inspectorSize = Math.Clamp(ToolsWidth.ActualWidth - e.HorizontalChange, 276, Math.Max(276, ActualWidth * .3));
        ApplyPanels();
    }
    private void PlaceReaderTools(double width)
    {
        var pdf = _snapshot?.Layout.Kind == DocumentKind.Pdf;
        var together = width >= (pdf ? 1340 : 1240) && !_focus && !_writing && !_originalOnly && !_marginMode;
        var holder = together ? TopModes : LowerModes;
        if (holder.Child != ReaderBar)
        {
            TopModes.Child = null;
            LowerModes.Child = null;
            holder.Child = ReaderBar;
        }
        ReaderBar.Padding = together ? new Thickness(0) : new Thickness(9,4,_focus ? 151 : 9,4);
        ReaderBar.BorderThickness = new Thickness(0,0,0,together ? 0 : 1);
        TopDivider.Visibility = Show(together);
        PadLabel.Visibility = Show(width >= (together ? (pdf ? 1440 : 1350) : 1080));
    }

    private void ReadingPane_SizeChanged(object sender, SizeChangedEventArgs args) =>
        AdjustReadingToolbar(args.NewSize.Width);

    private void AdjustReadingToolbar(double width)
    {
        if (width < 1) return;
        var room = width - (_focus ? 135 : 0);
        ScaleDown.Visibility = ScaleUp.Visibility = Show(room > 535 && TopModes.Child is null);
        ModeParallel.Visibility = Show(room > 482 || ModeParallel.IsChecked == true);
        ModeParallel.Content = "并排";
        foreach (var mode in new[] { ModeDual, ModeParallel, ModeOriginal, ModeTranslation })
            mode.Padding = new Thickness(room < 525 ? 4 : 9, 3, room < 525 ? 4 : 9, 3);
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ApplyPanels();
        if (e.WidthChanged && (e.NewSize.Width < 1040) != (e.PreviousSize.Width < 1040)) UpdateHeader();
    }
    private void Brand_Click(object sender, RoutedEventArgs e) => ShowHome(true);
    private void Settings_Click(object sender, RoutedEventArgs e) => _services.LaunchTool("Settings");
    private void Stop_Click(object sender, RoutedEventArgs e) => _task?.Cancel();

    private bool CanReplace()
    {
        if (!ImagesReady()) return false;
        if (!Methods.TryClose()) return false;
        if (Busy || !MayLeaveCorrections()) return false;
        if (FlushStudy()) return true;
        if (!_dirty && !_rows.Any(HasDraft)) return true;
        return MessageBox.Show(this, "有尚未保存的译文、修订或摘录。放弃这些修改并继续吗？",
            "轻译 · 研读台", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    private static bool HasDraft(ReadingParagraph row) =>
        row.Draft is not null && row.Draft != (row.Block.Translation ?? "");

    internal bool ConfirmExit()
    {
        if (!Methods.TryClose()) return false;
        if (_closing) return true;
        if (!ImagesReady()) return false;
        if (!MayLeaveCorrections()) return false;
        if (FlushStudy() && !Busy) return true;
        if (!_dirty && !Busy && !_rows.Any(HasDraft)) return true;
        var message = Busy ? "任务还在进行，关闭将停止任务并放弃尚未保存的内容。仍要关闭吗？"
            : "译文、笔记或修订尚未保存。仍要关闭吗？\n选择“否”返回，按 Ctrl+S 可保存本篇研读。";
        return MessageBox.Show(this, message, "关闭研读台", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No) == MessageBoxResult.Yes;
    }

    internal void CloseForExit()
    {
        _closing = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!ConfirmExit()) { e.Cancel = true; return; }
        _closing = true;
        PictureDetail.Close(false);
        _saveDelay.Stop();
        _findTimer.Stop();
        _scrollTimer?.Stop();
        Margins.Reset();
        _speech.Dispose();
        _task?.Cancel();
        PagePreview.Clear();
        base.OnClosing(e);
    }

    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
