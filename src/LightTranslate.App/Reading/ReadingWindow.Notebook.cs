using System.Windows;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private bool _writing;
    private bool HasNotes => PageNotes.Annotations.Count > 0 || _terms.Count > 0 || _rows.Any(r => r.Note is not null);

    private void ConnectNotebook()
    {
        PagePreview.ToolChanged += writing =>
        {
            PageNotes.EndCrop();
            SetWriting(writing, keepTool: true);
        };
        PagePreview.AnnotationRequested += (page, rect, kind, quote) =>
            _ = CaptureAnnotationAsync(page, rect, kind, quote);
        PagePreview.Message += message => Notify(message);
        PagePreview.MarkerClicked += item =>
        {
            SetWriting(true);
            PageNotes.Open(item);
            PagePreview.LocateAnnotation(item);
        };
        PageNotes.Changed += () =>
        {
            SetDirty();
            PagePreview.SetAnnotations(PageNotes.Annotations);
            RefreshCounts();
            if (!_sync && _filter == ReadingFilter.Notes) RefreshLinks();
        };
        PageNotes.Selected += note =>
        {
            if (_pdfAvailable) PagePreview.LocateAnnotation(note);
        };
        PageNotes.FormulaPreview.FormulaCopyRequested += CopyFormula;
        PageNotes.ToMatrix.Visibility = PageNotes.CaptureToPad.Visibility = Show(Library is not null);
        PageNotes.MatrixRequested += async () => await ShowMatrixAsync();
        PageNotes.MaterialRequested += async () => await ChoosePadAsync();
        PageNotes.ActiveChanged += () => { ShowRelatedMaterial(); PlanSave(false); };
        PageNotes.Completed += () => SetWriting(false);
        PageNotes.ExportRequested += () => _ = ChooseOutputAsync("Notes");
        PageNotes.FeishuRequested += () => _ = ChooseOutputAsync("Feishu");
        PageNotes.FilteredRequested += () => _ = ChooseOutputAsync("FilteredNotes");
        PageNotes.CropRequested += note =>
        {
            if (note is null)
            {
                if (_writing && PagePreview.Region.IsChecked == true) PagePreview.SetWriting(true);
                return;
            }
            if (!_pdfAvailable) { PageNotes.EndCrop(); Notify("请先关联原 PDF。", true); return; }
            PagePreview.StartRecrop(note);
            Notify($"在第 {note.Page} 页重新框选。按 Esc 取消重裁。");
        };
    }

    private void PageNotes_Click(object sender, RoutedEventArgs e) => SetWriting(true);
    internal void OpenPageNotes() => SetWriting(true);

    private void SetWriting(bool enabled, bool keepTool = false)
    {
        if (_snapshot?.Layout.Kind != DocumentKind.Pdf) return;
        if (!enabled) PageNotes.EndCrop();
        if (enabled && _marginMode) { _fromMargins=true; _marginMode=false; }
        if (!enabled && _fromMargins)
        {
            _marginMode=_pdfAvailable; _fromMargins=false;
            if (PageNotes.Active is { IsMargin:true } selected)
            {
                _regionKey=AreaKey(selected.Id);
                SelectOwner(selected.Page,selected.Bounds);
            }
            else ClearRegion();
        }
        _writing = enabled;
        PlanSave(false);
        _focus = false;
        _peek = _pdfAvailable && !_marginMode;
        if (!keepTool) PagePreview.SetWriting(enabled);
        ApplyPanels();
        UpdateHistory();
        HideReference();
        Prev.Visibility = Next.Visibility = Show(!enabled);
        if (enabled) ReadPosition.Text = "原页笔记  ·  仅本机";
        else RefreshSelected();
        if (enabled)
        {
            SetWritingHint();
            if (PageNotes.Active is not null) ShowRelatedMaterial();
            if (_pdfAvailable && PageNotes.Active is { } note && !keepTool) PagePreview.LocateAnnotation(note);
            Notify(_pdfAvailable ? "点注整图、表格或段落，单字取符号，框选可保留任意细节。按 Esc 返回正文。" :
                "已恢复保存过的图片和笔记。请先关联原件，再添加原页笔记。");
        }
        else Notify("本次笔记已保留。按 Ctrl+S 保存进度，或导出 Word、PDF、Markdown。");
    }

    private void SetWritingHint()
    {
        TranslateMenu.Visibility = Visibility.Collapsed;
        PageNotes.Recrop.IsEnabled = _pdfAvailable;
        CompareButton.IsEnabled = false;
    }

    private async void Illustration_Click(object sender, System.Windows.Input.MouseButtonEventArgs args)
    {
        if (Busy || sender is not ReadingIllustration { DataContext: ReadingParagraph row }) return;
        args.Handled = true;
        if (!_pdfAvailable)
        {
            ShowInspector();
            Inspector.AddNote();
            return;
        }
        await CaptureBlockAsync(row);
    }

    internal async Task CaptureBlockAsync(ReadingParagraph row)
    {
        if (_snapshot?.Layout.Kind != DocumentKind.Pdf || !_pdfAvailable || Busy) return;
        var block = row.Block;
        if (block.Rect.IsEmpty || block.SkipReason == ReadingGuide.PageImageReason)
        {
            SetWriting(true);
            Notify("请在原页框选要记录的区域。");
            return;
        }
        var kind = PageAnnotationPolicy.KindOf(block.Kind);
        var existing = PageNotes.Annotations.FirstOrDefault(item => item.Page == block.PageNumber &&
            item.Bounds == block.Rect && item.Kind == kind);
        Paragraphs.SelectedItem = row;
        if (existing is not null)
        {
            SetWriting(true);
            PageNotes.Open(existing);
            PagePreview.LocateAnnotation(existing);
            Notify("已打开此图的笔记。需要独立记录时可在原页重新点注。");
            return;
        }
        var quote = block.Text;
        if (kind is AnnotationKind.Figure or AnnotationKind.Table)
        {
            var target = kind == AnnotationKind.Figure ? DocumentBlockKind.FigureCaption : DocumentBlockKind.TableCaption;
            var same = _rows.Where(r => r.Block.Kind == target && r.Block.PageNumber == block.PageNumber &&
                RelatedIllustration(r) == row).Take(2).ToArray();
            if (same.Length == 1) quote = same[0].Block.Text;
        }
        await CaptureAnnotationAsync(block.PageNumber, block.Rect, kind, quote);
    }

    internal async Task CaptureAnnotationAsync(int page, ScreenRect bounds, AnnotationKind kind, string quote)
    {
        if (Busy || _snapshot is not { } book || !_pdfAvailable) return;
        if (PageNotes.Recropping is not null &&
            (kind != AnnotationKind.Area || page != PageNotes.Active?.Page))
        {
            Notify("仅可在同一页框选新边界。按 Esc 取消本次重裁。", true);
            return;
        }
        await FileOperation("正在本机截取原页…", async token =>
        {
            if (!await HasMatchingPdfAsync(book, token))
            {
                _pdfAvailable = false;
                PagePreview.Clear();
                ApplyPanels();
                Notify("原件已经移动或改变。请先重新关联原 PDF。", true);
                return;
            }
            var note = await new PdfAnnotationService(_services.Renderer)
                .CaptureAsync(book.Layout, page, bounds, kind, quote, token);
            token.ThrowIfCancellationRequested();
            if (!_writing) SetWriting(true);
            PageNotes.CaptureToPad.ToolTip = "将此图文笔记整理到研究笔记  Ctrl+J";
            if (PageNotes.UpdateCrop(note))
            {
                Notify("已更新选区，标题和笔记保留。可以撤销重裁。");
                return;
            }
            PageNotes.Add(note);
            PagePreview.LocateAnnotation(note);
            Notify("已截取第 " + page + " 页的" + note.KindName + "，可直接输入笔记。Ctrl+S 加密保存。");
        });
        if (!_closing && _writing && PageNotes.Active is not null) PageNotes.Comment.Focus();
    }
}
