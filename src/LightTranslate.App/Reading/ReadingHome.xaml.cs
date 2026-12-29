using System.Windows;
using System.Windows.Controls;
using LightTranslate.Infrastructure.Settings;
using LightTranslate.Infrastructure.Reading;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class ReadingHome : UserControl
{
    internal event Action<string>? Requested;
    public ReadingHome()
    {
        InitializeComponent();
        SetPage("Home");
    }

    // 首页偏好与翻译配置隔离。只在切换封面时写入，不保存文章或目录信息。
    private string? _preferencePath;
    private LibraryItem? _last, _writingPad;
    private Guid? _currentPaper;
    private bool _currentModified;
    private bool _coverOpen;
    private bool _needsSetup, _localOnly;

    internal void SetModelState(bool configured,bool localOnly,string model)
    {
        var wasMissing=_needsSetup;
        _localOnly=localOnly;
        _needsSetup=!localOnly && !configured;
        if (wasMissing && configured) SetInputInfo();
        TranslateButton.IsEnabled=_needsSetup || !string.IsNullOrWhiteSpace(InputBox.Text);
        TranslateButton.Content=_needsSetup ? "设置翻译模型" : "翻译并研读";
        TranslateButton.ToolTip=_needsSetup ? "保留输入并打开设置。配置后仍需主动提交。" :
            $"将当前片段发给 {model} 翻译　Ctrl+Enter";
        ReadButton.Content=localOnly ? "开始研读" : "本机阅读";
        EnterTip.Text=localOnly ? "本机阅读　Ctrl + Enter" : _needsSetup ? "阅读无需密钥" : $"发送给 {model}　Ctrl + Enter";
        EnterTip.ToolTip=EnterTip.Text;
        SizeInput();
    }
    internal void SetCoverPreference(string? path)
    {
        _preferencePath = path;
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (new System.IO.FileInfo(path) is { Exists: true, Length: < 40 })
                ApplyCover(System.IO.File.ReadAllText(path).Trim() == "landscape");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { }
    }

    private void ApplyCover(bool landscape)
    {
        Scientific.Visibility = landscape ? Visibility.Collapsed : Visibility.Visible;
        Landscape.Visibility = landscape ? Visibility.Visible : Visibility.Collapsed;
        CoverSwap.Content = landscape ? "切换为曲面图" : "切换为山水图";
        CoverSwap.ToolTip = landscape ? "切换为双峰曲面" : "切换为书山插画";
    }

    private void Swap_Click(object sender, RoutedEventArgs args)
    {
        var landscape = Landscape.Visibility != Visibility.Visible;
        ApplyCover(landscape);
        if (string.IsNullOrEmpty(_preferencePath)) return;
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_preferencePath)!);
            System.IO.File.WriteAllText(_preferencePath, landscape ? "landscape" : "research");
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            CoverSwap.ToolTip = "当前封面仅在本次窗口中生效";
        }
    }

    internal void ShowShortcuts(ApplicationSettings settings, int count)
    {
        OcrShortcut.Text = settings.OcrHotkey;
        EnglishShortcut.Text = settings.ChineseToEnglishHotkey;
        DocumentShortcut.Text = settings.DocumentHotkey;
        // 用户自定义长组合键时优先保留工具全名。
        foreach (var key in new[] { DocumentShortcut, OcrShortcut, EnglishShortcut })
        {
            key.MaxWidth = 68;
            key.ToolTip = key.Text;
            key.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        VocabularyCount.Text = count.ToString("N0");
        VocabularyCount.ToolTip = $"本机有 {count:N0} 个词条";
        var enabled = settings.IsSelectionEnabled;
        SelectionStateText.Text = enabled ? "全局划词" : "划词已暂停";
        SelectionThumb.HorizontalAlignment = enabled ? System.Windows.HorizontalAlignment.Right : System.Windows.HorizontalAlignment.Left;
        SelectionTrack.SetResourceReference(Border.BackgroundProperty, enabled ? "ReaderPrimary" : "ReaderSubtle");
        SelectionState.ToolTip = $"点击{(enabled ? "暂停" : "启用")}全局划词。直译快捷键 {settings.SelectionHotkey}";
        System.Windows.Automation.AutomationProperties.SetName(SelectionState, enabled ? "已启用，点击暂停全局划词" : "已暂停，点击启用全局划词");
    }

    internal void ContinueReading(string? title, bool modified, Guid? paper = null)
    {
        _currentPaper = paper;
        _currentModified = modified;
        ContinueTitle.Text = title;
        SyncContinue();
        ContinueButton.ToolTip = modified ? $"{title} · 修改未保存" : title;
        PageScroll.ScrollToTop();
    }

    private void Action_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string action }) Requested?.Invoke(action);
    }

    private void Desk_Click(object sender, RoutedEventArgs e)
    {
        SetPage("Home");
        PageScroll.ScrollToTop();
        PageScroll.Focus();
    }

    internal void SetPage(string name)
    {
        var library = name is "Shelf" or "Notebooks";
        DeskArea.Visibility = PageScroll.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
        Shelf.Visibility = library ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (tab, active) in new[] { (Desk, !library), (ShelfTab, name == "Shelf"), (NotebooksTab, name == "Notebooks") })
        {
            if (active) tab.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "FolioSelection");
            else tab.Background = System.Windows.Media.Brushes.Transparent;
            tab.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, active ? "ReaderTitle" : "ReaderProse");
            tab.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    internal event Action<LibraryItem>? RecentRequested;
    internal event Action<string>? TopicRequested;

    private void ShowTopics(LibraryItem[] papers)
    {
        TopicLinks.Children.Clear();
        DeskTopics.Visibility=Show(papers.Length>0);
        foreach (var group in papers.GroupBy(item=>item.Category).OrderBy(g=>g.Key=="未分类").Take(6))
        {
            var name=group.Key;
            var line=new StackPanel { Orientation=System.Windows.Controls.Orientation.Horizontal };
            line.Children.Add(new TextBlock {Text=name,MaxWidth=150,TextTrimming=TextTrimming.CharacterEllipsis,
                VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeights.SemiBold});
            line.Children.Add(new TextBlock { Text=group.Count()+" 篇",Margin=new Thickness(9,0,0,0),
                VerticalAlignment=VerticalAlignment.Center,Style=(Style)FindResource("Quiet") });
            var link=new Button {Content=line,Style=(Style)FindResource("Soft"),Margin=new Thickness(0,0,10,7),
                Padding=new Thickness(12,5,12,5),ToolTip=$"{name}　·　{group.Sum(i=>i.Notes)} 条笔记\\n上次阅读　{group.First().ShelfTitle}"};
            link.Click+=(_,_)=>TopicRequested?.Invoke(name);
            TopicLinks.Children.Add(link);
        }
    }

    internal void UpdateRecent(IReadOnlyList<LibraryItem> all, bool paused)
    {
        var papers = all.Where(i => !i.IsNotebook && !i.Archived).ToArray();
        var notebooks = all.Where(i => i.IsNotebook && !i.Archived).ToArray();
        LibraryCount.Text = papers.Length.ToString();
        PadCount.Text = notebooks.Length.ToString();
        PrivacyHint.Text = paused ? "已暂停自动保存。按 Ctrl+S 手动保存进度。" : "仅在本机加密保存";
        PrivacyHint.ToolTip = "文献库可以暂停自动保存。只有主动翻译、精校或提问时才会发送相应内容。";
        Recent.Children.Clear();
        ShowTopics(paused ? [] : papers);
        _last = paused ? null : papers.FirstOrDefault();
        _writingPad = paused ? null : notebooks.FirstOrDefault();
        ResumePad.Visibility = Show(_writingPad != null);
        if (_writingPad is { } pad)
        {
            PadTitle.Text = pad.Title;
            RecentPad.ToolTip = "继续编辑「" + pad.Title + "」";
            PadLocation.Text = pad.Writing is { } at ? $"第 {at.Number} 项 / 共 {pad.Notes} 项　{at.Kind}" : $"{pad.Notes} 项";
        }
        SyncContinue();
        var show = _last is not null;
        RecentArea.Visibility = Show(show);
        ShowCover.Visibility = Show(show);
        LastAnchor.Visibility = Visibility.Collapsed;
        if (_last is { } last)
        {
            LastTitle.Text = last.ShelfTitle;
            LastPaper.ToolTip = last.Title;
            LastDetail.Text = string.Join("    /    ", new[] { last.Type, last.CategoryLine, last.SourceGroup, $"第 {last.Position} 段，共 {last.Total} 段",
                last.Notes > 0 ? $"{last.Notes} 条笔记" : "" }.Where(x => x.Length > 0));
            var others = papers.Skip(1).Take(3).ToArray();
            if (others.Length == 0) others = notebooks.Skip(1).Take(3).ToArray();
            RecentName.Text = papers.Length > 1 ? "最近打开" : "研究笔记";
            NoOther.Visibility = Show(others.Length == 0);
            NoOther.Text = "文献中的图表与摘录可用 Ctrl+J 收入研究笔记。";
            foreach (var paper in others)
            {
                var line = new DockPanel { Margin = new Thickness(0, 1, 0, 1) };
                var order = new TextBlock { Text = paper.IsNotebook ? $"{paper.Notes} 项" : paper.Percent + "%",
                    Style = (Style)FindResource("TypeIndex"), VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10,0,0,0) };
                DockPanel.SetDock(order, Dock.Right);
                line.Children.Add(order);
                var label = new TextBlock { Text = paper.ShelfTitle, VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontFamily = (System.Windows.Media.FontFamily)FindResource("BookText") };
                line.Children.Add(label);
                var button = new Button { Content = line, Height = 45, ToolTip = paper.Title + "\n" + paper.Detail,
                    Style = (Style)FindResource("Bare"), Padding = new Thickness(3,0,5,0) };
                button.Click += (_, _) => ResumeItem(paper);
                var top = new Border { BorderThickness = new Thickness(0,0,0,1), Child = button };
                top.SetResourceReference(Border.BorderBrushProperty, "ReaderLine");
                Recent.Children.Add(top);
            }
            _ = ShowPassageAsync(last);
        }
        RefreshSamples();
        SizeInput();
    }

    private async Task ShowPassageAsync(LibraryItem last)
    {
        if (Shelf.Library is not { } library || library.Paused) return;
        try
        {
            var excerpt = await Task.Run(() =>
            {
                var snapshot = library.Load(last.Id).Paper;
                if (snapshot is null) return "";
                var block = snapshot.Layout.Blocks.FirstOrDefault(b => b.Id == snapshot.CurrentBlockId);
                var note = snapshot.Notes.FirstOrDefault(n => n.BlockId == snapshot.CurrentBlockId);
                return ReadingGuide.Snippet(new[] { note?.Comment, block?.Translation, block?.Text,
                    snapshot.Annotations.LastOrDefault()?.Comment, snapshot.Notes.LastOrDefault()?.Comment }
                    .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && x != last.Title) ?? "", length: 146);
            });
            if (_last != last || library.Paused) return;
            LastExcerpt.Text = excerpt;
            LastAnchor.Visibility = Show(excerpt.Length > 0);
        }
        catch (Exception e) when (StudyLibrary.StorageError(e))
        { if (_last == last) LastAnchor.Visibility = Visibility.Collapsed; }
    }

    private void SyncContinue() =>
        ContinueButton.Visibility = Show(!string.IsNullOrEmpty(ContinueTitle.Text) &&
            (_currentModified || _currentPaper is null || _last?.Id != _currentPaper));

    private void ResumeItem(LibraryItem entry)
    {
        if (!entry.IsNotebook && entry.Id == _currentPaper)
            Requested?.Invoke("Continue");
        else
            RecentRequested?.Invoke(entry);
    }

    private void RecentPad_Click(object sender, RoutedEventArgs e)
    { if (_writingPad is { } pad) ResumeItem(pad); }

    private void Last_Click(object sender, RoutedEventArgs e)
    { if (_last is not null) ResumeItem(_last); }

    private static Visibility Show(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void ShowCover_Click(object sender, RoutedEventArgs args)
    {
        _coverOpen = !_coverOpen;
        RefreshSamples();
        if (_coverOpen) Cover.BringIntoView();
    }

    private void RefreshSamples()
    {
        var show = _last is null || _coverOpen;
        Cover.Visibility = CoverSwap.Visibility = ExamplesTitle.Visibility = ExamplesHeader.Visibility = Show(show);
        ShowCover.Content = show ? "收起示例" : "研读示例";
    }

    private void FocusComposer(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs args)
    {
        Dispatcher.BeginInvoke(SizeInput, System.Windows.Threading.DispatcherPriority.Background);
    }

    private void SizeInput()
    {
        if (Composer is null || EnterTip is null || ActualHeight <= 0) return;
        var compact = ActualHeight < 707;
        var writing = InputBox.IsKeyboardFocusWithin || InputBox.Text.Length > 0;
        var idle = _last is not null && !writing;
        InputBox.VerticalScrollBarVisibility = idle ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto;
        Composer.Height = idle ? 56 : writing ? Math.Clamp(ActualHeight * .20, 95, 210) :
            compact ? 48 : 54;
        InputBox.Padding = writing ? new Thickness(18, 14, 18, 8) : new Thickness(18, 11, 18, 4);
        ComposerActions.Visibility = Show(!idle);
        InputHint.Text = idle && !_needsSetup && !_localOnly ? "在这里粘贴段落，按 Ctrl+Enter 翻译" :
            "粘贴中文或英文段落，支持 LaTeX 公式…";
        ComposerTitle.Margin = new Thickness(0, compact ? 16 : 33, 0, compact ? 9 : 13);
        ExamplesHeader.Margin = new Thickness(0, compact ? 16 : 38, 0, compact ? 8 : 12);
        RecentArea.Margin = new Thickness(0, compact ? 13 : 26, 0, 5);
    }

    private void Text_Changed(object sender, TextChangedEventArgs e)
    {
        if (InputHint is null || ClearButton is null) return;
        var length = InputBox.Text.Length;
        SizeInput();
        var empty = string.IsNullOrWhiteSpace(InputBox.Text);
        ReadButton.IsEnabled = !empty;
        TranslateButton.IsEnabled = _needsSetup || !empty;
        InputHint.Visibility = length == 0 ? Visibility.Visible : Visibility.Hidden;
        ClearButton.Visibility = length == 0 ? Visibility.Collapsed : Visibility.Visible;
        SetInputInfo();
    }

    internal void SetInputInfo(string? message=null,bool warning=false)
    {
        var length=InputBox.Text.Length;
        InputCount.Text=message ?? (length==0 ? "" : $"{length:N0} / {InputBox.MaxLength:N0} 字符");
        InputCount.SetResourceReference(TextBlock.ForegroundProperty,warning ? "WarningBrush" : "ReaderSubtle");
    }

    private void Clear_Click(object sender, RoutedEventArgs args)
    {
        InputBox.Focus();
        InputBox.SelectAll();
        InputBox.SelectedText = "";
    }

    private void Paste_Click(object sender, RoutedEventArgs args)
    {
        InputBox.Focus();
        try { InputBox.Paste(); }
        catch (System.Runtime.InteropServices.ExternalException) { InputCount.Text = "剪贴板正忙，请重试"; }
    }

    private void Home_SizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (args.NewSize.Width < 1 || args.NewSize.Height < 1) return;
        var slim = args.NewSize.Width < 1020;
        var compact = args.NewSize.Height < 707;
        Rail.Tag = slim ? "Slim" : "Normal";
        RailWidth.Width = new GridLength(slim ? 64 : 216);
        SideContent.Margin = slim ? new Thickness(7,0,7,12) : new Thickness(14,0,14,13);
        Mark.Margin = new Thickness(slim ? 8 : 11, compact ? 24 : 33, 0, compact ? 14 : 26);
        ToolsLabel.Visibility = Wordmark.Visibility = Show(!slim);
        ModelButton.Visibility = Show(!slim || LocalTools.Visibility == Visibility.Visible);
        SelectionTrack.Visibility = Show(!slim);
        RailScroll.Margin = new Thickness(0, compact ? 9 : 20,0,2);
        RailSeparator.Margin = new Thickness(11,compact ? 10 : 19,11,compact ? 10 : 19);
        LocalTools.Margin = new Thickness(13,8,10,0);
        foreach (var item in new[] { Desk, ShelfTab, NotebooksTab, MatrixTab, VocabularyButton, OpenCollected,
            LayoutButton, OcrButton, ExtractButton, EnglishButton, SelectionState })
        {
            item.Height = compact ? 33 : 40;
            item.HorizontalContentAlignment = slim ? System.Windows.HorizontalAlignment.Center : System.Windows.HorizontalAlignment.Stretch;
        }
        SearchAll.HorizontalContentAlignment = slim ? System.Windows.HorizontalAlignment.Center : System.Windows.HorizontalAlignment.Stretch;
        var edge = slim ? 38 : Math.Clamp((args.NewSize.Width - 810) * .116, 39, 78);
        Page.Margin = new Thickness(edge, compact ? 38 : 57, edge, 22);
        FrontRule.Margin = new Thickness(0, compact ? 9 : 15, 0,0);
        PlateButton.Height = NoteExample.Height = ExampleButton.Height = compact ? 50 : 61;
        Plot.Height = compact ? 145 : 182;
        DeskFooter.Margin = new Thickness(edge, 0, edge, 0);
        ContinueTitle.MaxWidth = Math.Clamp(args.NewSize.Width * .15, 88, 208);
        SizeInput();
    }
}
