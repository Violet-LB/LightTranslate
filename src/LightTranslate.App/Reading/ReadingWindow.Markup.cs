using LightTranslate.Core.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    internal Task SelectionPaste { get; private set; } = Task.CompletedTask;

    private Task PendingImages() => Task.WhenAll(Margins.NoteTools.Import, PageNotes.NoteTools.Import,
        Inspector.NoteTools.Import, SelectionPaste);

    private bool ImagesReady()
    {
        if (PendingImages().IsCompleted) return true;
        Notify("笔记图片正在处理，请等插入完成后再切换文档或关闭。");
        return false;
    }

    private async Task<bool> AwaitImagesAsync()
    {
        var document = _snapshot;
        while (!_closing && ReferenceEquals(document, _snapshot))
        {
            var activity = PendingImages();
            if (activity.IsCompleted) return true;
            await activity;
        }
        return false;
    }

    private void ConnectMarginMarkup()
    {
        foreach (var view in new[] { Margins.NoteMath, Margins.Excerpt, PageNotes.CaptionTranslation, Inspector.NoteAnswer,
            PageNotes.FormulaPreview, Inspector.FormulaPreview, Methods.Definition, Methods.Answer, Methods.Quote, Methods.Paragraph })
        {
            view.FormulaCopyRequested += CopyFormula;
            view.SelectionCopyRequested += CopyMathSelection;
        }
        Margins.Translated.SelectionCopyRequested += CopyMathSelection;
        Margins.NoteTools.Commit = ApplyMarginMarkup;
        foreach (var editor in new[] { Margins.NoteTools, PageNotes.NoteTools, Inspector.NoteTools })
            editor.Message += message => Notify(message);
        Margins.MarkSelection += async (color, underline) => await MarkTextAsync(color, underline);
        Margins.MarkPending += async (color, underline) => await MarkPendingAsync(color, underline);
        Margins.NoteTools.RemainingBytes = PageNotes.NoteTools.RemainingBytes = Inspector.NoteTools.RemainingBytes =
            () => MarginMarkup.MaxBookBytes - _rows.Sum(r => r.Note?.Markup?.Size ?? 0)
                - PageNotes.Annotations.Sum(a => a.Markup?.Size ?? 0)
                - (_snapshot?.Previous.Sum(p => p.Note?.Markup?.Size ?? 0) ?? 0);
    }

    private bool ApplyMarginMarkup(MarginMarkup? next)
    {
        if (!_marginMode || _closing || _sync || _loading || Current is not { } row ||
            Margins.Selected is not { } selected || selected.Key != (_regionKey ?? row.Block.Id)) return false;
        if (SelectedRegion is { } saved)
        {
            PageNotes.SaveMargin(saved with { Markup = next });
        }
        else if (_pendingArea is { DraftImage: { } draft } pending)
        {
            SaveImage(pending, draft with { Markup = next });
        }
        else if (_regionKey == null && !selected.Graphic)
        {
            var prior = row.Note ?? new ReadingNote(row.Block.Id, ReadingNote.Categories[0], "");
            row.SetNote(prior with { Markup = next });
            SetDirty();
            RefreshCounts();
            if (_filter == ReadingFilter.Notes || _searchText.Length > 0) RefreshLinks();
        }
        else return false;
        DrawMarginPage(false);
        return true;
    }

    internal async Task MarkTextAsync(MarginColor color, bool underline = false)
    {
        if (Busy || _closing || Margins.TextSelection is not { } selection || !Enum.IsDefined(color)) return;
        if (!PreparePaperExcerpt()) return;
        if (_pendingArea != null) await MarkPendingAsync(color, underline);
        else if (SelectedRegion is { } note && note.Quote == selection.Text.Trim())
            ApplyMarginMarkup((note.Markup ?? new MarginMarkup()) with { Color = color, UnderlineOnly = underline });
    }

    private async Task MarkPendingAsync(MarginColor color, bool underline)
    {
        if (Busy || _closing || !_marginMode || _pendingArea is not { } selection || _regionKey != selection.Key) return;
        if (await RetainForMarkupAsync(selection) is { } note &&
            ApplyMarginMarkup((note.Markup ?? new MarginMarkup()) with
            {
                Color = color,
                UnderlineOnly = underline && note.TextLines is { Count: > 0 }
            }))
            Notify("已保留选文与颜色。可在页边补充笔记，图片和笔记不会随翻译发送。");
    }

    private async Task<PageAnnotation?> RetainForMarkupAsync(MarginPassage selection)
    {
        // 只复用逐行坐标和引文都相同的笔记，不能覆盖碰巧拥有同一外框的其他选区。
        var existing = PageNotes.Annotations.FirstOrDefault(n => n.IsMargin && n.Page == selection.Page &&
            n.Quote == selection.Source.Trim() && (selection.TextLines != null
                ? n.TextLines != null && n.TextLines.SequenceEqual(selection.TextLines)
                : n.TextLines == null && n.Label == selection.Label && SameRegion(n.Bounds, selection.Bounds)));
        if (existing != null)
        {
            Margins.ClearTextSelection();
            _areaEdited = false;
            MarginChosen(AreaKey(existing.Id));
        }
        else await KeepBeforeUsingAsync();
        if (_closing || !_marginMode || SelectedRegion is not { } note ||
            note.Quote != selection.Source.Trim() || note.Page != selection.Page ||
            !SameRegion(note.Bounds, selection.Bounds)) return null;
        return note;
    }

    internal bool TryPasteSelection(bool preferText, System.Windows.IDataObject? input = null)
    {
        if (Busy || _closing || !_marginMode || !SelectionPaste.IsCompleted) return false;
        try
        {
            var batch = MarginImageCodec.Capture(input ?? System.Windows.Clipboard.GetDataObject(), preferText);
            if (batch == null)
            {
                if (!preferText) Notify("请先复制一张图片，文字可直接粘到校对区。");
                return false;
            }
            SelectionPaste = PasteToSelectionAsync(batch);
            return true;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Notify("读取剪贴板图片失败，请重新复制。", true);
            return true;
        }
    }

    private async Task PasteToSelectionAsync(MarginImageCodec.Batch batch)
    {
        try
        {
            if (batch.Count > MarginMarkup.MaxPictures)
            {
                Notify($"每条笔记最多可放 {MarginMarkup.MaxPictures} 张图片。", true);
                return;
            }
            if (Margins.TextSelection != null && !PreparePaperExcerpt()) return;
            if (_pendingArea is not { } area || area.DraftImage != null) return;
            Notify("正在为选文插入图片…");
            var photos = await Task.Run(batch.Decode);
            if (_closing || Busy || !_marginMode || _pendingArea?.Key != area.Key)
            {
                if (!_closing) Notify("选文已切换，图片未插入。");
                return;
            }
            if (await RetainForMarkupAsync(_pendingArea) != null && Margins.NoteTools.Insert(photos))
            {
                FocusComment();
                Notify("图片已放入选文笔记，点图即可圈画。");
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Notify("图片未插入。请复制 PNG、JPEG 或 BMP 图片后重试。", true);
        }
        finally { batch.Dispose(); }
    }
}
