using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Ocr;
using LightTranslate.Infrastructure.Reading;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using UserControl = System.Windows.Controls.UserControl;

namespace LightTranslate.App;

public partial class MethodWorkspace : UserControl
{
    private sealed record Choice(string Display, MethodFigure? Figure);
    private sealed record LoadedFigure(MethodGuide Guide, BitmapSource? Bitmap, byte[]? Picture, string Warning);

    private ReadingServices? _services;
    private ReadingSnapshot? _paper;
    private bool _available, _switching, _reveal, _loading;
    private int _index;
    private CancellationTokenSource? _render;
    private UIElement? _returnFocus;
    private readonly LocalSpeech _voice = new();
    private readonly Dictionary<string, MethodLesson> _lessons = [];
    private byte[]? _original;
    private byte[]? _mapPng;
    private MethodRoadmap? _roadmap, _questions;
    private MethodPassage? _source;
    private DiagramLabel? _node;
    private string _warning = "";
    private Func<CancellationToken, Task<bool>>? _verify;
    internal MethodGuide? Guide { get; private set; }
    internal MethodLesson? Lesson { get; private set; }
    internal MethodStep? ActiveStep => Lesson != null && _index < Lesson.Steps.Count ? Lesson.Steps[_index] : null;
    internal bool IsOpen => Visibility == Visibility.Visible;
    internal bool Ready => IsOpen && !_loading && Lesson != null;
    private bool Testing => Practice.IsChecked == true;
    private bool Hidden => Testing && !_reveal;
    private bool OnlineEnabled => _services is { LocalOnly: false };
    private string GroupKey => Guide?.Figure?.Id ?? "article";
    internal event Action<MethodPassage>? SourceRequested;
    internal event Action<LibraryItem>? NotebookRequested;

    public MethodWorkspace()
    {
        InitializeComponent();
        Diagram.LabelSelected += SelectNode;
        Ink.Finished += () =>
        {
            Figures.IsEnabled = true;
            ArrangeColumns();
        };
        _autosave.Tick += SaveTick;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    internal async Task OpenAsync(ReadingSnapshot snapshot, ReadingServices services, Guid paperId,
        bool available, Func<CancellationToken, Task<bool>> verify, MethodFigure? selected)
    {
        if (IsOpen) return;
        _paper = snapshot;
        _services = services;
        _verify = verify;
        _available = available;
        _returnFocus = Keyboard.FocusedElement as UIElement;
        _switching = true;
        _loading = true;
        _lessons.Clear();
        Practice.IsChecked = false;
        FocusQuestion.Clear();
        _voice.Stop();
        Online.Visibility = Show(OnlineEnabled);
        Gather.Visibility = Show(services.Library != null);
        Gather.IsEnabled = Export.IsEnabled = Figures.IsEnabled = false;
        Right.Visibility = Visibility.Hidden;
        ServiceStatus.Text = "";
        Loading.Text = "正在本机整理图注和方法段落…";
        Visibility = Visibility.Visible;
        ArrangeColumns();
        Focus();
        using var open = _render = new CancellationTokenSource();
        try
        {
            var setup = await Task.Run(() => PrepareBook(snapshot, paperId, services.Library), open.Token);
            if (open.IsCancellationRequested || _render != open || !IsOpen) return;
            LoadBook(setup, paperId);
            var figures = setup.Figures.ToList();
            if (selected != null)
            {
                var match = figures.FirstOrDefault(f => f.Page == selected.Page && !f.Bounds.IsEmpty &&
                    f.Bounds.OverlapRatio(selected.Bounds) > .72 &&
                    Math.Min(f.Bounds.Area, selected.Bounds.Area) > Math.Max(f.Bounds.Area, selected.Bounds.Area) * .65);
                if (match != null)
                {
                    selected = match with { Clip = selected.Clip, Bounds = selected.Bounds };
                    figures.Remove(match);
                }
                figures.Insert(0, selected);
            }
            foreach (var saved in snapshot.Annotations.Where(a => a.Kind == AnnotationKind.Figure || a.Label == "截图笔记"))
            {
                if (figures.Any(f => f.Page == saved.Page && !f.Bounds.IsEmpty && f.Bounds.OverlapRatio(saved.Bounds) > .85)) continue;
                figures.Add(new("note-" + saved.Id.ToString("N"), saved.Page, saved.Bounds,
                    "笔记原图", null, null, 0, saved.Image));
            }
            var choices = figures.Select(f => new Choice(f.Display, f)).ToList();
            choices.Add(new("按正文梳理　·　不依赖框架图", null));
            Figures.ItemsSource = choices;
            Figures.SelectedIndex = selected != null || figures.FirstOrDefault() is { Score: >= 16 } ? 0 : choices.Count - 1;
            _switching = false;
            Figures.IsEnabled = true;
            _render = null;
            await LoadChoiceAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (IsOpen && _render == open)
                Loading.Text = "未能读取关联笔记，请返回论文检查本机文献库。没有改动已保存的内容。";
        }
        finally
        {
            if (_render == open) _render = null;
        }
    }

    private async void Figure_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_switching && IsOpen) await LoadChoiceAsync();
    }

    private async Task LoadChoiceAsync()
    {
        if (Figures.SelectedItem is not Choice choice || _paper == null || _services == null) return;
        _render?.Cancel();
        CancelModel();
        _voice.Stop();
        Diagram.Close(false);
        _index = 0;
        _loading = true;
        _original = _mapPng = null;
        _roadmap = _questions = null;
        Guide = null;
        Lesson = null;
        Right.Visibility = Visibility.Hidden;
        Gather.IsEnabled = Export.IsEnabled = false;
        Loading.Text = "正在提取原图与可核对的段落…";
        using var render = _render = new CancellationTokenSource();
        try
        {
            var result = await PrepareFigureAsync(_paper, _services, choice.Figure, render.Token);
            if (!IsOpen || render.IsCancellationRequested || _render != render) return;
            _original = result.Picture;
            _warning = result.Warning;
            Guide = result.Guide;
            var archive = _book?.Archive(Guide);
            var demo = _paper.Layout.SourcePath == MethodExample.PathName ? MethodExample.Read(Guide) : null;
            Lesson = _lessons.GetValueOrDefault(GroupKey) ?? archive?.Restore(Guide) ?? demo ?? Guide.Local;
            if (result.Bitmap != null)
            {
                var name = $"{choice.Figure?.Label}　·　第 {choice.Figure?.Page} 页";
                if (choice.Figure?.Inferred == true) name += "　按图注估计范围，请核对";
                Diagram.ShowDiagram(result.Bitmap, name, Guide.Labels);
            }
            _loading = false;
            _reveal = false;
            Loading.Text = "";
            Right.Visibility = Visibility.Visible;
            Gather.IsEnabled = Export.IsEnabled = true;
            ServiceStatus.Text = Lesson.Generated ? "已恢复讲解并重新比对原句，未重新发送。" :
                Lesson.Teaching ? "内置教学讲稿 · 未联网。可点击图中各个模块。" : "本机导读未联网。可根据所列片段生成讲解。";
            FocusQuestion.Clear();
            ChangeLesson();
            if (Lesson.Generated && archive is { LastTitle.Length: > 0 })
            {
                var at = Lesson.Steps.ToList().FindIndex(s => s.Title == archive.LastTitle);
                if (at >= 0) Go(at);
                else if (archive.LastTitle == "完整复述") Go(Lesson.Steps.Count);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (_render == render && IsOpen) Loading.Text = "导读暂时无法显示。请换一张图，或选择按正文梳理。";
        }
        finally { if (_render == render) _render = null; }
    }

    private async Task<LoadedFigure> PrepareFigureAsync(ReadingSnapshot paper, ReadingServices services,
        MethodFigure? figure, CancellationToken token)
    {
        var source = paper.Layout;
        BitmapSource? bitmap = null;
        var warning = "";
        DiagramLabel[] labels = [];
        byte[]? png = null;
        if (figure != null)
        {
            try
            {
                var image = figure.Clip;
                if (source.Kind == DocumentKind.Pdf && !figure.Bounds.IsEmpty)
                {
                    var known = paper.Annotations.FirstOrDefault(n => n.Page == figure.Page &&
                        n.Kind == AnnotationKind.Figure && n.Bounds.OverlapRatio(figure.Bounds) > .95 &&
                        Math.Min(n.Bounds.Area, figure.Bounds.Area) > Math.Max(n.Bounds.Area, figure.Bounds.Area) * .9);
                    if (_available && _verify != null && await _verify(token))
                    {
                        if (image == null)
                        {
                            var cut = await new PdfAnnotationService(services.Renderer).CaptureAsync(source, figure.Page,
                                figure.Bounds, AnnotationKind.Area, "", token);
                            image = cut.Image;
                        }
                        var page = source.Pages.FirstOrDefault(p => p.PageNumber == figure.Page);
                        if (page != null)
                        {
                            try
                            {
                                labels = await Task.Run(() => DiagramLabel.FromPage(
                                    PdfLayoutExtractor.ReadPageText(source, page, token), figure.Bounds), token);
                            }
                            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                            { warning = "未能提取图中文字，可继续对照原文。"; }
                        }
                    }
                    image ??= known?.Image;
                }
                if (image != null) bitmap = await Task.Run(() => NoteThumbnail.Read(image, 4096, 4096), token);
                else if (source.Kind == DocumentKind.Markdown && figure.Graphic != null && source.SourcePath.Length > 0)
                {
                    var folder = Path.GetDirectoryName(source.SourcePath) ?? "";
                    bitmap = await Task.Run(() => ReadingIllustration.ReadFigure(folder, figure.Graphic.Text), token);
                }
                if (bitmap != null)
                {
                    // 重编码可见像素，避免上传附带文件元数据或手写层的容器。
                    png = await Task.Run(() => MethodRoadmap.Png(bitmap), token);
                    if (labels.Length < 2)
                    {
                        try
                        {
                            var recognized = await Task.Run(() => TesseractOcrEngine.ReadDiagramLabels(png, token), token);
                            if (recognized.Length > labels.Length) labels = recognized;
                        }
                        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
                        {
                            // 识别失败仍保留原图，用户可以继续核对图注。
                        }
                        warning = labels.Any(l => l.FromOcr) ? "部分图中文字来自本机英文 OCR，请核对。" :
                            "图中可定位文字很少，可按图注和正文对照。";
                    }
                }
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            { bitmap = null; }
            if (bitmap == null) warning = "原图不可用，当前显示正文路线。可回到原页框选需要的图。";
        }
        token.ThrowIfCancellationRequested();
        var guide = await Task.Run(() => MethodGuide.Build(source, figure, labels, token), token);
        return new(guide, bitmap, png, warning);
    }

    private void Workspace_SizeChanged(object sender, SizeChangedEventArgs args) => ArrangeColumns();

    private void ArrangeColumns()
    {
        if (!IsOpen || ActualWidth < 100) return;
        SideWidth.Width = new GridLength(Ink.IsOpen ? Math.Clamp(ActualWidth * .59, 400, 960)
            : Math.Clamp(ActualWidth * .345, 365, 532));
        Memo.MaxHeight = ActualHeight < 660 ? 61 : 110;
    }
}
