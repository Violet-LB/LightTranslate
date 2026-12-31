using System.IO;
using System.Windows;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private StudyLibrary? Library => _services.Library;
    private StudySession? _session;
    private readonly DispatcherTimer _saveDelay = new(DispatcherPriority.Background);
    private int _revision;
    private bool _needsCommit;
    private bool _contentPending;
    private bool _saving;
    private string _libraryStatus = "";
    private bool _originalOnly;
    private bool _tracked;
    private int _homeGeneration;
    private long _firstPending;
    internal LibraryItem? CurrentItem => _session?.Entry;

    private void ConnectLibrary()
    {
        if (Library is null) return;
        Home.LibraryTools.Visibility = Inspector.ResearchTools.Visibility = Visibility.Visible;
        Home.Shelf.Library = Library;
        Home.Shelf.Requested += async (match, revision) => await OpenLibraryAsync(match, revision);
        Home.Shelf.Command += HomeAction;
        Home.Shelf.CatalogChanged += async ()=>await ShowRecentAsync();
        Home.TopicRequested += async topic=>await ShowShelfAsync(false,topic);
        Home.Shelf.PrivacyChanged += () =>
        {
            if (Library.Paused)
            {
                _saveDelay.Stop();
                _needsCommit = false;
                _libraryStatus = "";
            }
            else PlanSave(_dirty || _rows.Any(HasDraft));
            _ = ShowRecentAsync();
        };
        Home.RecentRequested += async entry => await OpenLibraryAsync(new(entry, ""));
        _saveDelay.Tick += async (_, _) =>
        {
            _saveDelay.Stop();
            if (_closing || !_needsCommit) return;
            if (_loading || _saving) { _saveDelay.Start(); return; }
            await CommitAsync();
        };
        Inspector.DraftChanged += () => PlanSave(true);
        Loaded += async (_, _) => await ShowRecentAsync();
    }

    internal async Task ContinueLastPaperAsync()
    {
        if (Library==null || Library.Paused || Busy || _closing) return;
        try
        {
            var latest=await Task.Run(()=>Library.List().FirstOrDefault(item=>!item.Archived && !item.IsNotebook && !item.IsCopy));
            if(latest!=null && !HasDocument && !Busy && !_closing && string.IsNullOrEmpty(Home.InputBox.Text))
                await OpenLibraryAsync(new(latest,""));
        }
        catch(Exception error) when(StudyLibrary.StorageError(error)) { Notify("上次的文献暂时不可用，可在文献库选择。",true); }
    }

    private async Task ShowRecentAsync()
    {
        if (Library is null) return;
        var generation = ++_homeGeneration;
        try
        {
            var all = await Task.Run(()=>Library.Paused ? Library.List() : Library.Catalog());
            if (!_closing && generation == _homeGeneration) Home.UpdateRecent(all, Library.Paused);
        }
        catch (Exception error) when (StudyLibrary.StorageError(error))
        { Home.PrivacyHint.Text = "本机文献库暂时无法读取，请手动保存研读存档。"; }
    }

    private bool AutoEnabled => _session is not null && _tracked && Library?.Paused == false;

    private void PlanSave(bool edit)
    {
        if (_session is null || _closing || _sync || _snapshot is null || Library?.Paused != false) return;
        if (edit) _tracked = _contentPending = true;
        if (!_tracked) return;
        if (!_needsCommit) _firstPending = Environment.TickCount64;
        _needsCommit = true;
        _revision++;
        if (edit && _libraryStatus != "待保存")
        {
            _libraryStatus = "待保存";
            UpdateHeader();
        }
        var left = Math.Clamp(7000 - (Environment.TickCount64 - _firstPending), 100, edit ? 950 : 3000);
        _saveDelay.Stop();
        _saveDelay.Interval = TimeSpan.FromMilliseconds(left);
        _saveDelay.Start();
    }

    private StudyData CaptureStudy()
    {
        var data = Snapshot();
        if (_translating || data.Layout.Blocks.Any(b => b.Status == DocumentBlockStatus.Translating))
            data = data with { Layout = data.Layout.WithBlocks(data.Layout.Blocks.Select(b =>
                b.Status == DocumentBlockStatus.Translating
                    ? b with { Status = string.IsNullOrEmpty(b.Translation) ? DocumentBlockStatus.Pending : DocumentBlockStatus.Done }
                    : b)) };
        return new(data, null)
        {
            Drafts = _rows.Where(HasDraft).ToDictionary(r => r.Block.Id, r => r.Draft!),
            ActiveImage = PageNotes.Active?.Id, Annotating = _writing, ReadOriginal = _originalOnly
        };
    }

    private Task SaveState(StudySession session, bool checkpoint)
    {
        if (checkpoint || _contentPending || session.Entry is null || Current is not { } current)
            return session.Commit(CaptureStudy(), checkpoint);
        var (first, fraction) = ViewAnchor();
        return session.CommitProgress(new ReadingProgress(current.Block.Id, current.Anchor.Index + 1,
            _pinned?.Block.Id ?? "", first?.Block.Id ?? "", fraction, _mode, _scale, SavedAppearance(), PageNotes.Active?.Id,
            _writing, _originalOnly));
    }

    internal async Task<bool> CommitAsync(bool checkpoint = false)
    {
        if (!await AwaitImagesAsync()) return false;
        if (_session is not { } session || !AutoEnabled || _snapshot is null) return false;
        var revision = _revision;
        _saveDelay.Stop();
        _saving = true;
        _libraryStatus = "加密保存中";
        UpdateHeader();
        try
        {
            await SaveState(session, checkpoint);
            if (_session != session) return true;
            if (revision == _revision)
            {
                _needsCommit = _contentPending = false;
                _libraryStatus = "已存入文献库";
            }
            if (Home.IsVisible) { Home.ContinueReading(_snapshot?.Layout.Title, _needsCommit, CurrentItem?.Id); await ShowRecentAsync(); }
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            if (session != _session) return false;
            _libraryStatus = "自动保存失败";
            _needsCommit = _contentPending = true;
            Notify("文献库无法保存。请按 Ctrl+Shift+S 另存研读文件，或导出笔记。", true);
            return false;
        }
        finally
        {
            _saving = false;
            if (!_closing && _session == session) UpdateHeader();
        }
    }

    // 退出和切换文稿的同步边界。后台写只触及快照和文件，绝不等待 UI 线程。
    private bool FlushStudy()
    {
        if (!AutoEnabled || _session is null || _snapshot is null) return false;
        _saveDelay.Stop();
        try
        {
            if (_needsCommit || _session.Entry is null) SaveState(_session, false).GetAwaiter().GetResult();
            else _session.Drain();
            _needsCommit = _contentPending = false;
            _libraryStatus = "已存入文献库";
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            _libraryStatus = "自动保存失败";
            Notify("无法保存到文献库。请另存本机研读文件。", true);
            return false;
        }
    }

    internal async Task ShowShelfAsync(bool notebooks,string? topic=null)
    {
        if (Library is null || Busy) return;
        if (AutoEnabled && _needsCommit) await CommitAsync();
        ShowHome(true);
        Home.SetPage(notebooks ? "Notebooks" : "Shelf");
        await Home.Shelf.RefreshAsync(notebooks, true,topic);
        Home.Shelf.Query.Focus();
    }

    internal async Task OpenLibraryAsync(LibraryMatch match, Revision? copy = null)
    {
        if (Library is null || Busy) return;
        if (match.Item.IsNotebook)
        {
            await OpenPadAsync(match.Item, copy, match.Element);
            return;
        }
        if (!CanReplace()) return;
        await FileOperation("正在打开加密文献…", token => RestoreStudyAsync(match, copy, token));
    }

    private async Task RestoreStudyAsync(LibraryMatch match, Revision? copy, CancellationToken token,
        string? relocatedPath = null)
    {
        if (Library is null) return;
        var entry = match.Item;
        var data = await Task.Run(() => Library.Load(entry.Id, copy?.Stamp), token);
        if (data.Paper is not { } doc) return;
        if (copy is not null)
            doc = doc with { Layout = doc.Layout with { Title = doc.Layout.Title + "（恢复副本）" } };
        if (relocatedPath != null)
        {
            if (copy != null || doc.Layout.Kind != DocumentKind.Pdf || doc.SourceDigest != entry.Digest ||
                !string.Equals(doc.Layout.SourcePath, entry.Location, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("存档已更新，原来的笔记没有改动。请重新打开这份 PDF。");
            doc = doc with { Layout = doc.Layout with { SourcePath = relocatedPath } };
            data = data with { Paper = doc };
        }
        var available = await HasMatchingPdfAsync(doc, token);
        if (relocatedPath != null && !available)
            throw new InvalidDataException("PDF 在打开期间发生变化，没有更改原来的笔记或位置。");
        var old = data;
        if (available && copy==null && PdfStudyUpgrade.Needed(doc))
        {
            data = await TryReparseAsync(data,token);
            doc = data.Paper!;
        }
        var upgraded = !ReferenceEquals(old,data);
        var lookup = match.Block.Length > 0 || match.Image is not null;
        if (lookup || upgraded)
            doc = doc with { Appearance = doc.Appearance with { ActiveMargin = null, PdfPosition = null } };
        if (match.Block.Length > 0 && doc.Layout.FindBlock(match.Block)!=null)
            doc = doc with { CurrentBlockId = match.Block, ViewportBlockId = match.Block, ViewportFraction = 0 };
        await IndexAsync(doc, "", available, token);
        if (_closing || !ReferenceEquals(doc, _snapshot)) return;
        _session = new StudySession(Library, copy is null ? entry : null);
        _tracked = true;
        foreach (var draft in data.Drafts)
            if (_byId.TryGetValue(draft.Key, out var row))
            {
                row.Draft = draft.Value;
                row.DraftWarning = "从加密草稿恢复，核对后再应用。";
            }
        if (match.Image is not null || !lookup && data.Annotating && !upgraded)
        {
            SetWriting(true);
            if (doc.Annotations.FirstOrDefault(n => n.Id == (match.Image ?? data.ActiveImage)) is { } note)
            {
                PageNotes.Open(note);
                if (available) PagePreview.LocateAnnotation(note);
            }
        }
        else if (data.ReadOriginal && available && !lookup && !upgraded) ShowOriginal();
        if (match.Block.Length > 0) BothModes.IsChecked = true;
        _libraryStatus = copy is null ? "已从文献库恢复" : "已恢复为副本";
        RefreshInspector();
        UpdateHeader();
        if (copy is not null)
        {
            if (Library.Paused) { _dirty = true; Notify("恢复副本未保存。按 Ctrl+S 另存。"); }
            else await CommitAsync(true);
        }
        else if (upgraded || relocatedPath != null)
        {
            PlanSave(true);
            var saved = !Library.Paused && await CommitAsync(true);
            if (Library.Paused || saved)
            {
                var message = relocatedPath == null ? "" : "已根据 PDF 内容找回这篇文献的进度和笔记。";
                if (upgraded) message += UpgradeMessage(doc);
                Notify(message + (Library.Paused ? "自动保存已暂停。" : "已保留原版本。"));
            }
        }
        else PlanSave(false);
        if (data.Drafts.Count > 0) Notify($"已恢复 {data.Drafts.Count} 处待确认修订，原译文仍保留。");
    }

    private async Task<bool> ResumeExistingAsync(string path, CancellationToken token)
    {
        if (Library is null || Library.Paused || path == TeachingPdf || path == MethodExample.PathName) return false;
        var list = await Task.Run(Library.List, token);
        var same = list.Where(x => !x.Archived && !x.IsNotebook && x.Digest.Length > 0 &&
            string.Equals(path, x.Location, StringComparison.OrdinalIgnoreCase)).ToArray();
        var canRecover = IsLocalPdfPath(path) && list.Any(x => !x.Archived && !x.IsNotebook && x.Type == "PDF");
        if (same.Length == 0 && !canRecover) return false;
        var hash = await ReadingFile.DigestAsync(path, token);
        var found = same.FirstOrDefault(x => x.Digest == hash && !x.Title.EndsWith("（恢复副本）", StringComparison.Ordinal));
        if (found != null)
        {
            await RestoreStudyAsync(new(found, ""), null, token);
            return true;
        }
        if (!canRecover) return false;
        var moved = await Task.Run(() => FindMovedOriginal(list, path, hash), token);
        if (moved == null || Library.Paused) return false;
        await RestoreStudyAsync(new(moved, ""), null, token, path);
        return true;
    }

    private static string TeachingPdf => Path.Combine(AppContext.BaseDirectory, "examples", "Recall-example.pdf");
    private void ShowOriginal()
    {
        if (!_pdfAvailable || _snapshot is null || Current is null) return;
        _focus = _writing = _marginMode = false;
        _peek = _originalOnly = true;
        PagePreview.SetWriting(false);
        ApplyPanels();
        PagePreview.UpdateLayout();
        PagePreview.FitOriginal();
        PlanSave(false);
        Notify("整页阅读 · Page Up / Page Down 翻页，点击正文返回对应段落，右键摘图。");
    }

    private void Original_Click(object sender, RoutedEventArgs args) => ShowOriginal();

    private void ReturnReader()
    {
        _peek = _originalOnly = false;
        ApplyPanels();
        if (Current is not null) Reveal(Current);
        PlanSave(false);
    }

    private async void Library_Click(object sender, RoutedEventArgs args) => await ShowShelfAsync(false);
    private async void Pads_Click(object sender, RoutedEventArgs args) => await ShowShelfAsync(true);
}
