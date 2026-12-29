using System.Windows;
using System.Windows.Input;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Core.Text;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private PdfTextRange? _checkingSelection;

    internal bool PaperTextKey(Key key,ModifierKeys mods)
    {
        if (!_marginMode || !Margins.IsVisible || ReferenceDrawer.IsVisible || Actions.IsVisible) return false;
        if (key==Key.Escape && Margins.InlineSelection && !Busy)
        {
            Margins.ClearTextSelection();
            if (_pendingArea!=null) MarginRequest("Close");
            return true;
        }
        if (key==Key.Escape && Margins.CancelSelection()) return true;
        if (Margins.TextSelection==null || !Margins.Viewport.IsKeyboardFocused) return false;
        if (mods == ModifierKeys.Shift && !Busy && Margins.AdjustSelection(key)) return true;
        if (mods==ModifierKeys.Control && key is Key.C or Key.Insert)
        { PaperTextAction("CopyText");return true; }
        if (mods==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.C)
        { PaperTextAction("CopyLocation");return true; }
        if (mods==ModifierKeys.Control && key==Key.Enter)
        {
            if (Margins.InlineSelection) MarginRequest("Translate");
            else PaperTextAction("Lookup");
            return true;
        }
        if (mods==ModifierKeys.None && key==Key.E || mods==ModifierKeys.Control && key==Key.D)
        {
            if (!Busy && PreparePaperExcerpt()) MarginRequest("Write");
            return true;
        }
        return false;
    }

    private async void PaperTextAction(string action)
    {
        if (!_marginMode || _closing || _snapshot is not { } book || Margins.TextSelection is not { } selected)
            return;
        var page=Margins.CurrentPage;
        var text=selected.Text;
        if (action is "CopyText" or "CopyLocation")
        {
            var location=action=="CopyLocation" ? $"\n〔PDF 第 {page} 页 · 选文〕" : "";
            Copy(text+location,$"已复制所选原文，共 {text.Length} 个字符。");
            return;
        }
        if (!Busy && (action is "Expanded" or "AdjustedInline" || action == "Selected" && selected.Lines.Length > 1)
            && text.Length<=SelectionTextPolicy.MaximumTranslationLength)
        {
            if (!PreparePaperExcerpt(action == "AdjustedInline")) return;
            Margins.RestoreSelection(selected, inline: true);
            Notify($"已选 {text.Length} 个字符　Shift+单击调整 · Ctrl+C 复制 · E 写笔记"+(LocalOnly?"":" · Ctrl+Enter 译到页边"));
            if (action=="Selected" && Margins.SendOnSelection)
            {
                var key=_regionKey;
                var valid=await HasMatchingPdfAsync(book,default);
                if (_closing || Busy || !_marginMode || _snapshot!=book || key!=_regionKey ||
                    !ReferenceEquals(Margins.TextSelection,selected) || !Margins.SendOnSelection) return;
                if (!valid) { Notify("PDF 原件已变化，未发送选文。",true); return; }
                await TranslateAreaAsync();
            }
            return;
        }
        if (action is "Selected" or "Adjusted" or "AdjustedInline")
        {
            if (action == "AdjustedInline" && _pendingArea != null)
            {
                MarginRequest("Close");
                Margins.RestoreSelection(selected, inline: false);
            }
            HideReference();
            Notify($"已选 {text.Length} 个字符　Shift+单击调整 · Ctrl+C 复制" +
                (LocalOnly ? "" : " · Ctrl+Enter 查译") + " · Esc 取消");
            if (action != "Selected" || !Margins.SendOnSelection) return;
        }
        if (Busy) return;
        if (action=="ToMargin") { PreparePaperExcerpt(); return; }
        if (LocalOnly || ExcerptRequested==null)
        { Notify("本机阅读可复制原文或添加译注，查译请使用完整版。"); return; }
        if (text.Length>SelectionTextPolicy.MaximumTranslationLength || QuickSelection.IsSensitive(text))
        { Notify("选文过长或可能含有敏感信息，未发送。请缩小选区。",true);return; }
        if (ReferenceEquals(_checkingSelection,selected)) return;
        _checkingSelection=selected;
        try
        {
            var valid=await HasMatchingPdfAsync(book,default);
            if (_closing || Busy || !_marginMode || _snapshot!=book || Margins.CurrentPage!=page ||
                !ReferenceEquals(Margins.TextSelection,selected) || action=="Selected" && !Margins.SendOnSelection) return;
            if (!valid) { Notify("PDF 原件已变化，未发送选文。请重新打开文档。",true); return; }
            var cursor=System.Windows.Forms.Cursor.Position;
            var anchor=new ScreenPoint(cursor.X,cursor.Y);
            var terms=_terms.Where(t=>t.AppearsIn(text)).ToArray();
            ExcerptRequested?.Invoke(text,anchor,terms);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closing) Notify("暂时无法查译，选文已保留，可以复制或重试。",true);
        }
        finally { if (ReferenceEquals(_checkingSelection,selected)) _checkingSelection=null; }
    }

    // 选文是独立的临时状态。仅在主动转到页边或收录时才与笔记关联，切勿用外接矩形重读整行。
    private bool PreparePaperExcerpt(bool adjusting = false)
    {
        if (Busy || !_marginMode || Margins.TextSelection is not { } range || Margins.CurrentPage<1) return false;
        if (Margins.InlineSelection) return _pendingArea!=null || SelectedRegion!=null;
        var page=Margins.CurrentPage;
        var bounds=range.Bounds;
        if (range.Text.Length>SelectionTextPolicy.MaximumTranslationLength)
        { Notify("选文超过 8000 个字符，可直接复制或分段选择。",true);return false; }
        // 微调连续选文时复用当前卡片，保留其位置和展开状态。校对过的草稿仍走暂存流程。
        if (adjusting && !_areaEdited && _pendingArea is { DraftImage: null } current && current.Page == page)
        {
            _marginError = _marginStream = "";
            _pendingArea = current with { Bounds = bounds, Source = range.Text, TextLines = range.Lines };
            SelectOwner(page, bounds);
            DrawMarginPage(false);
            return true;
        }
        Margins.ClearTextSelection();
        ClearRegion();
        HideReference();
        _regionKey=AreaKey(Guid.NewGuid());
        _pendingArea = new(_regionKey, page, bounds, "选文译注", range.Text, "", "", true, true, false,
            TextLines: range.Lines);
        SelectOwner(page,bounds);
        DrawMarginPage(false);
        Notify("已把所选文字放到页边，可校正后翻译或写笔记。");
        return true;
    }
}
