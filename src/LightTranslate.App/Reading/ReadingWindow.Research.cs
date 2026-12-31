using System.IO;
using System.Windows;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    internal async Task<NotebookWindow?> OpenPadAsync(LibraryItem? entry, Revision? copy = null, Guid? select = null,
        bool template = false, string name = "新研究笔记", NoteItem[]? additions = null)
    {
        if (Library is null) return null;
        try
        {
            NotebookWindow? pad = null;
            if (entry is not null && copy is null)
                pad = System.Windows.Application.Current.Windows.OfType<NotebookWindow>()
                    .FirstOrDefault(w => w.Entry?.Id == entry.Id);
            if (pad is null)
            {
                var notebook = entry is null
                    ? template ? ResearchNotebook.Review(name) : ResearchNotebook.New(name)
                    : (await Task.Run(() => Library.Load(entry.Id, copy?.Stamp))).Notebook!;
                if (copy is not null) notebook = notebook with { Title = notebook.Title + "（恢复副本）" };
                if (_closing) return null;
                pad = new NotebookWindow(Library, notebook, copy is null ? entry : null, select,
                    template || copy is not null) { WindowStartupLocation = WindowStartupLocation.CenterScreen };
                pad.FollowSource += async material =>
                {
                    var target = System.Windows.Application.Current is App app ? app.WindowForSource(material.Paper) : this;
                    if (target is not null && !target._closing && !target.Busy)
                    {
                        await target.FollowAsync(material);
                        if (target.CurrentItem?.Id == material.Paper) target.OfferReturn(pad);
                    }
                };
                pad.Closed += async (_, _) =>
                {
                    if (_closing || !Home.IsVisible) return;
                    await ShowRecentAsync();
                    if (Home.Shelf.IsVisible) await Home.Shelf.RefreshAsync(true);
                };
                pad.Show();
            }
            if (pad.WindowState == WindowState.Minimized) pad.WindowState = WindowState.Normal;
            pad.Activate();
            if (select is { } id) pad.GoTo(id);
            if (additions is { Length: > 0 })
            {
                if (pad.OfferMaterials(additions) && !Library.Paused) await pad.SaveAsync(true);
            }
            return pad;
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex))
        { Notify("笔记本未能打开，请在研究笔记中选择历史版本。", true); return null; }
    }

    internal async Task FollowAsync(NoteItem item)
    {
        if (Library is null || Busy) return;
        if (CurrentItem?.Id != item.Paper)
        {
            LibraryItem? source;
            try { source = (await Task.Run(Library.List)).FirstOrDefault(paper => paper.Id == item.Paper); }
            catch (Exception e) when (StudyLibrary.StorageError(e)) { Notify("暂时无法打开出处。原图仍保存在研究笔记中。", true); return; }
            if (source is null) { Notify("原文献已不在库中，整理稿中的摘录仍可查看。", true); return; }
            await OpenLibraryAsync(new(source, "", item.Block, item.CropId));
            if (CurrentItem?.Id != source.Id) return;
        }
        if (Home.IsVisible) ShowHome(false);
        if (item.CropId is { } crop && PageNotes.Annotations.FirstOrDefault(a => a.Id == crop) is { } annotation)
        {
            SetWriting(true);
            PageNotes.Open(annotation);
            if (_pdfAvailable) PagePreview.LocateAnnotation(annotation);
        }
        else if (_byId.TryGetValue(item.Block, out var row))
        {
            if (_writing) SetWriting(false);
            if (_originalOnly) ReturnReader();
            Jump(row);
        }
        else if (item.Block.Length == 0 && item.CropId is null) Notify("已打开对比记录的来源论文。");
        else Notify("已回到来源论文，原条目可能已移除。整理稿仍保留收录时的内容。", true);
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private async void PadOpen_Click(object sender, RoutedEventArgs e) => await ChoosePadAsync();

    private WeakReference<NotebookWindow>? _quickDestination;
    private bool _includeContext, _choosing;
    private Guid? _lastAddition;
    private void ForgetNotebook()
    {
        if (_quickDestination!=null && _quickDestination.TryGetTarget(out var previous))
        {
            previous.NameBox.TextChanged-=DestinationRenamed;
            previous.Closed-=DestinationClosed;
        }
        _quickDestination=null;
        _lastAddition=null;
        QuickTarget.Visibility=Visibility.Collapsed;
        ViewAddition.Visibility=Visibility.Collapsed;
        QuickName.Text="";
        QuickAppend.ToolTip=null;
        PadOpen.ToolTip="整理到研究笔记  Ctrl+J";
    }

    private void DestinationRenamed(object sender,System.Windows.Controls.TextChangedEventArgs e) =>
        RefreshQuickDestination();

    private void DestinationClosed(object? sender,EventArgs e) => ForgetNotebook();

    private void RefreshQuickDestination()
    {
        var pad=CurrentPad();
        if (_closing || Home.IsVisible || _snapshot==null || pad==null || Library?.Paused!=false)
        {
            QuickTarget.Visibility=Visibility.Collapsed;
            return;
        }
        var title=pad.NameBox.Text.Trim();
        if (title.Length==0) title="未命名笔记";
        QuickName.Text="追加到「"+title+"」";
        QuickAppend.ToolTip=$"仅追加当前材料到「{title}」  Ctrl+Shift+J\n按 Ctrl+J 更换目标或选择多项。";
        QuickAppend.IsEnabled=!Busy && !_choosing;
        ViewAddition.Visibility=Show(_lastAddition!=null);
        ViewAddition.IsEnabled=QuickAppend.IsEnabled;
        QuickTarget.Visibility=Visibility.Visible;
    }

    private async void QuickAppend_Click(object sender,RoutedEventArgs e) => await ChoosePadAsync(true);

    private void ViewAddition_Click(object sender,RoutedEventArgs e)
    {
        if (_lastAddition is not { } id || CurrentPad() is not { } pad || Library?.Paused!=false) return;
        if (pad.ShowMaterial(id)) return;
        Notify("材料已移位或笔记正在编辑，请在笔记中查看。",true);
    }

    internal void RememberNotebook(NotebookWindow pad, bool includeContext)
    {
        ForgetNotebook();
        _quickDestination = new(pad);
        _includeContext = includeContext;
        pad.NameBox.TextChanged+=DestinationRenamed;
        pad.Closed+=DestinationClosed;
        RefreshQuickDestination();
        PadOpen.ToolTip = "整理到研究笔记  Ctrl+J\n追加到上次选中的笔记本  Ctrl+Shift+J";
    }

    private NotebookWindow? CurrentPad() => _quickDestination != null &&
        _quickDestination.TryGetTarget(out var target) && target.IsLoaded ? target : null;

    internal async Task ChoosePadAsync(bool quick = false)
    {
        if (!await AwaitImagesAsync()) return;
        if (_choosing || Library is null || Busy || _snapshot is null) return;
        if (_marginMode && Margins.TextSelection!=null && !PreparePaperExcerpt()) return;
        if (quick && _marginMode && (!Margins.TargetInView() || ReferenceDrawer.IsVisible))
        {
            Notify(ReferenceDrawer.IsVisible ? "请先收起预览，或转到引用位置再追加。" : "请先点选要追加的段落或原图。");
            return;
        }
        if(_marginMode && _pendingArea!=null)
        {
            await KeepBeforeUsingAsync();
            if (SelectedRegion==null || _closing) return;
        }
        _choosing = true;
        RefreshQuickDestination();
        var session = _session;
        var destination = quick && !Library.Paused ? CurrentPad() : null;
        try
        {
            var selected = Current;
            if (!_writing && SelectedRegion==null && _pdfAvailable && selected?.Block.Kind is Core.Documents.DocumentBlockKind.Figure or
                Core.Documents.DocumentBlockKind.Table or Core.Documents.DocumentBlockKind.Formula)
                await CaptureBlockAsync(selected);
            var image = SelectedRegion ?? PageNotes.Active;
            var takingImage = _writing || SelectedRegion!=null;
            var book = Snapshot();
            var text = _selection;
            if (!Library.Paused)
            {
                _tracked = true;
                if (!await CommitAsync()) return;
            }
            var paper = Library.Paused ? Guid.Empty : CurrentItem?.Id ?? Guid.Empty;
            if (_closing || _session != session) return;
            if (destination is { IsLoaded: true } && !Library.Paused && paper != Guid.Empty)
            {
                NoteItem? single = null;
                if (takingImage && image != null)
                    single = NotebookMaterial.FromImage(book,paper,image,
                        AnnotationEvidence.Find(image, _rows.Select(r => r.Block).ToArray(),_connections),_includeContext);
                else if (!_writing && selected != null)
                    single = NotebookMaterial.FromText(book,paper,selected.Block,selected.Anchor.Index,selected.Note,text);
                if (single != null)
                {
                    var result = await destination.AppendFromReaderAsync(_includeContext ? single : single with { Context = "" });
                    if (!_closing && _session == session)
                    {
                        if (CurrentPad()==destination)
                        {
                            _lastAddition=result.Material;
                            ViewAddition.Content=result.Added?"查看刚追加的":"查看已有项";
                        }
                        Notify(result.Message, !result.Added);
                    }
                    return;
                }
            }
            var all = await Task.Run(() => NotebookMaterial.Collect(book, paper));
            var options = new List<MaterialGroup>();
            if (_writing && PageNotes.HasFilter)
            {
                var ids = PageNotes.Filtered.Select(a => a.Id).ToHashSet();
                var matches = all.Where(a => a.CropId is { } id && ids.Contains(id)).ToArray();
                if (matches.Length > 0) options.Add(new($"已筛选的 {matches.Length} 条原页笔记", matches));
            }
            if (takingImage && image is not null && all.FirstOrDefault(x => x.CropId == image.Id) is { } one)
                options.Add(new($"当前{image.KindName}　{image.Locator}", [one]));
            if (!takingImage && selected is not null)
            {
                var part = NotebookMaterial.FromText(book, paper, selected.Block, selected.Anchor.Index, selected.Note, text);
                options.Add(new(part.Quote != selected.Source ? "当前原文摘录" : "当前段落和笔记", [part]));
            }
            if (all.Length > 0)
                options.Add(new($"本篇原页笔记和段落摘录（{all.Length} 条）", all));
            options.Add(new("只打开笔记本，不添加素材", []));
            var candidates = await Task.Run(() => Library.List().Where(p => p.IsNotebook && !p.Archived).ToArray());
            if (_closing || Busy || session != _session) return;
            var dialog = new CollectDialog(options, candidates) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                var pad = await OpenPadAsync(dialog.Target, name: dialog.BookTitle.Text.Trim() is { Length: > 0 } name ? name : "研究笔记", additions: dialog.Items);
                if (pad is { IsLoaded: true })
                {
                    RememberNotebook(pad, dialog.Include.IsChecked == true);
                    Notify($"按 Ctrl+Shift+J 可将下一项直接追加到「{pad.Book.Title}」。");
                }
            }
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex)) { Notify("取材失败，未更改原页笔记。", true); }
        finally { _choosing = false; RefreshQuickDestination(); }
    }

    private async Task ShowMatrixAsync()
    {
        if (Library is null || Busy) return;
        try
        {
            NoteItem? evidence = null;
            if (!Home.IsVisible && Current is { } current && !Library.Paused)
            {
                _tracked = true;
                if (!await CommitAsync() || CurrentItem is not { } record) return;
                var book = Snapshot();
                if ((_writing || SelectedRegion!=null) && (SelectedRegion ?? PageNotes.Active) is { } annotated)
                    evidence = NotebookMaterial.FromImage(book, record.Id, annotated,
                        AnnotationEvidence.Find(annotated, book.Layout.Blocks, _connections), false);
                else if (!_writing)
                    evidence = NotebookMaterial.FromText(book, record.Id, current.Block, current.Anchor.Index, current.Note, _selection);
            }
            var list = await Task.Run(() => Library.List().Where(p => !p.IsNotebook && !p.Archived).ToArray());
            if (_closing) return;
            var matrix = new PaperMatrix(Library, list, evidence) { Owner = this };
            matrix.ShowDialog();
            if (matrix.RequestedEvidence is { } linked) await FollowAsync(linked);
            else if (matrix.RequestedPaper is { } id && list.FirstOrDefault(e => e.Id == id) is { } next)
                await OpenLibraryAsync(new(next, ""));
            else if (matrix.Output.Length > 0) await OpenPadAsync(null, name: "文献对比笔记", additions: matrix.Output);
        }
        catch (Exception ex) when (StudyLibrary.StorageError(ex)) { Notify("无法读取本机文献库。", true); }
    }

    private void ShowRelatedMaterial()
    {
        var visible = _rows.Select(row => row.Block).ToArray();
        if (PageNotes.Active is not { } item) return;
        var evidence = AnnotationEvidence.Find(item, visible, _connections);
        PageNotes.ShowEvidence(evidence, id =>
        {
            if (!_byId.TryGetValue(id, out var row)) return;
            SetWriting(false);
            Jump(row);
            Notify("已定位到正文引用。按 Ctrl+M 回到原页笔记。");
        });
    }
}
