using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using MessageBox = System.Windows.MessageBox;

namespace LightTranslate.App;

public partial class MethodWorkspace
{
    private sealed record Setup(MethodFigure[] Figures, string Key, LibraryItem? Entry, ResearchNotebook? Notes);

    private readonly DispatcherTimer _autosave = new() { Interval = TimeSpan.FromMilliseconds(640) };
    private StudySession? _session;
    private MethodNotebook? _book;
    private string _key = "";
    private bool _loadingMemo, _dirty, _exporting;
    private int _revision, _submitted = -1;
    private Task<LibraryItem>? _writing;
    private HandwrittenPage? _ink;
    private MethodStep WritingStep => ActiveStep ?? new("完整复述", "", "", null, "");
    internal ResearchNotebook? Notes => _book?.Book;
    internal LibraryItem? SavedNotebook => _session?.Entry;

    private static Setup PrepareBook(ReadingSnapshot source, Guid paperId, StudyLibrary? library)
    {
        var key = MethodNotebook.SourceKey(source, paperId);
        var match = library?.List().FirstOrDefault(i => i.IsNotebook && !i.IsCopy && !i.Archived && i.MethodSource == key);
        var saved = match == null ? null : library!.Load(match.Id, match.Stamp).Notebook;
        return new(MethodGuide.Figures(source.Layout), key, match, saved);
    }

    private void LoadBook(Setup setup, Guid paperId)
    {
        _key = setup.Key;
        _session = _services?.Library is { } library ? new StudySession(library, setup.Entry) : null;
        _book = new MethodNotebook(NotebookMaterial.DisplayTitle(_paper!), paperId, setup.Notes);
        _writing = null;
        _revision = 0;
        _submitted = -1;
        _dirty = false;
        SaveStatus.Text = _session == null ? "本次阅读 · 可导出" : _services!.Library!.Paused ?
            "已暂停自动保存" : setup.Entry == null ? "动笔后独立保存" : "已接续独立笔记";
    }

    private byte[]? SheetImage()
    {
        if (_original != null) return _original;
        if (Lesson == null) return null;
        _roadmap ??= MethodRoadmap.Make(Lesson, false);
        return _mapPng ??= MethodRoadmap.Png(_roadmap.Image);
    }

    private void RestoreMemo()
    {
        if (Guide == null || _book == null) return;
        var item = _book.Find(Guide, WritingStep);
        _loadingMemo = true;
        try
        {
            Memo.IsUndoEnabled = false;
            Memo.Text = item?.Body ?? "";
            Memo.CaretIndex = Memo.Text.Length;
            Memo.IsUndoEnabled = true;
            MemoHint.Visibility = Show(Memo.Text.Length == 0);
            MemoHint.Text = ActiveStep == null ? "不看原文，用自己的话说清整篇方法…" : "写下自己的理解，或画出这一步…";
            _ink = item?.Ink;
            PenTitle.Text = _ink == null ? "手写" : "继续手写";
        }
        finally { _loadingMemo = false; }
    }

    private void Memo_Changed(object sender, TextChangedEventArgs e)
    {
        if (_loadingMemo || !Ready) return;
        MemoHint.Visibility = Show(Memo.Text.Length == 0);
        CommitMemo();
    }

    private void CommitMemo()
    {
        if (Guide == null || _book == null) return;
        if (_book.Write(Guide, WritingStep, Memo.Text, _ink, SheetImage(), Lesson)) Changed();
    }

    private void Changed()
    {
        _dirty = true;
        _revision++;
        _autosave.Stop();
        if (_session == null) { SaveStatus.Text = "本次阅读 · 请导出"; return; }
        if (_services!.Library!.Paused) { SaveStatus.Text = "待手动保存"; return; }
        SaveStatus.Text = "待保存";
        _autosave.Start();
    }

    private void Pen_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready || Ink.IsOpen) return;
        if (!Ink.Begin(WritingStep.Title + " · 手写笔记", _ink, page =>
        {
            _ink = page;
            PenTitle.Text = page == null ? "手写" : "继续手写";
            CommitMemo();
        }))
        {
            SaveStatus.Text = "笔迹暂不可编辑，原图已保留";
            return;
        }
        _voice.Stop();
        Figures.IsEnabled = false;
        ArrangeColumns();
    }

    private Task<LibraryItem> Submit()
    {
        if (_submitted == _revision && _writing is { IsFaulted: false, IsCanceled: false }) return _writing;
        _submitted = _revision;
        return _writing = _session!.Commit(new(null, _book!.Book) { MethodSource = _key });
    }

    private async void SaveTick(object? sender, EventArgs e)
    {
        _autosave.Stop();
        if (_services?.Library?.Paused == false) await SaveBookAsync();
    }

    private async Task<bool> SaveBookAsync()
    {
        if (_session == null || _book == null) return false;
        if (!_dirty) return true;
        var version = _revision;
        var owner = _session;
        try
        {
            var result = await Submit();
            if (owner != _session || version != _revision) return false;
            Saved(result);
            return true;
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex))
        {
            if (_session == owner) SaveStatus.Text = "保存失败 · 请导出";
            return false;
        }
    }

    private void Saved(LibraryItem entry)
    {
        _dirty = false;
        SaveStatus.Text = entry.IsCopy ? "已保留为并行副本" : "已存入研究笔记";
    }

    private async void SaveExplicit()
    {
        if (!Ready || !Ink.Finish()) return;
        if (_session == null) Export_Click(this, new RoutedEventArgs());
        else await SaveBookAsync();
    }

    private void Collect()
    {
        if (_book == null || _paper == null || Guide == null || Lesson == null) return;
        if (_book.Collect(Guide, Lesson, SheetImage(), _paper) > 0) Changed();
    }

    private async void Gather_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready || _exporting || _session == null || !Ink.Finish()) return;
        Collect();
        if (!await SaveBookAsync() || _session?.Entry is not { } entry || !TryClose()) return;
        NotebookRequested?.Invoke(entry);
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!Ready || _book == null || _exporting || !Ink.Finish()) return;
        var valid = string.Concat(_book.Book.Title.Where(ch => !Path.GetInvalidFileNameChars().Contains(ch)));
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = ReadingGuide.Snippet(valid, length: 65) + ".feishu.docx",
            Filter = "飞书兼容 Word 文档|*.docx",
            DefaultExt = ".docx",
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            await ExportAsync(dialog.FileName);
            SaveStatus.Text = "已导出飞书稿 · 未上传";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { SaveStatus.Text = "导出未完成，请检查文件位置"; }
    }

    internal async Task ExportAsync(string target)
    {
        if (!Ready || _book == null || _exporting) throw new InvalidOperationException();
        Collect();
        var version = _revision;
        _exporting = true;
        Gather.IsEnabled = Export.IsEnabled = false;
        try
        {
            await NotebookExport.WriteResearchAsync(target, _book.Book, true, default,
                p => NotebookFormula.Render(p, Dispatcher, default));
            if (_session == null && version == _revision) _dirty = false;
        }
        finally
        {
            _exporting = false;
            Gather.IsEnabled = Export.IsEnabled = Ready;
        }
    }

    private void Back_Click(object sender, RoutedEventArgs e) => TryClose();

    internal bool TryClose()
    {
        if (!IsOpen) return true;
        if (_exporting || !Ink.Finish()) return false;
        _autosave.Stop();
        if (_dirty && _session != null && !_services!.Library!.Paused)
        {
            try { Saved(Submit().GetAwaiter().GetResult()); }
            catch (Exception ex) when (StudyLibrary.StorageError(ex)) { SaveStatus.Text = "尚未保存"; }
        }
        if (_dirty)
        {
            var consent = MessageBox.Show(Window.GetWindow(this),
                "当前笔记尚未保存。要放弃这次未保存的修改吗？选“否”可返回并导出飞书稿。", "方法笔记",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (consent != MessageBoxResult.Yes) return false;
        }
        _render?.Cancel();
        _render = null;
        CancelModel();
        _voice.Stop();
        _switching = true;
        ConfirmPanel.Visibility = Visibility.Collapsed;
        Diagram.Close(false);
        Figures.ItemsSource = null;
        _lessons.Clear();
        _attempts.Clear();
        Attempt.IsUndoEnabled = false;
        Attempt.Clear();
        _previewOptions = null;
        _session = null;
        _writing = null;
        _paper = null;
        _verify = null;
        _book = null;
        _original = _mapPng = null;
        _roadmap = _questions = null;
        _node = null;
        _source = null;
        Guide = null;
        Lesson = null;
        _ink = null;
        Visibility = Visibility.Collapsed;
        _loadingMemo = true;
        Memo.IsUndoEnabled = false;
        Memo.Clear();
        FocusQuestion.IsUndoEnabled = false;
        FocusQuestion.Clear();
        FocusQuestion.IsUndoEnabled = true;
        _loadingMemo = false;
        PayloadPreview.Text = Answer.Text = Quote.Text = Paragraph.Text = Definition.Text = "";
        if (_returnFocus is { IsVisible: true, IsEnabled: true } previous) previous.Focus();
        _returnFocus = null;
        return true;
    }
}
