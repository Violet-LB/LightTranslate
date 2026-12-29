using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using ComboBox = System.Windows.Controls.ComboBox;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using TextBoxBase = System.Windows.Controls.Primitives.TextBoxBase;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private sealed record Place(ReadingParagraph Selected, ReadingParagraph First, double Fraction,
        PdfReadingPosition? Position);
    private WeakReference<NotebookWindow>? _notebookOrigin;
    private (PaperLink Link, ReadingParagraph Row)[] _references = [];
    private int _referenceIndex;

    private Place CapturePlace(ReadingParagraph current)
    {
        var (first, fraction) = ViewAnchor();
        return new(current,first ?? current,fraction,_marginMode ? Margins.CapturePosition() : null);
    }

    private void MoveHistory(Stack<Place> from, Stack<Place> to)
    {
        if (Current is not { } row || !from.TryPop(out var target)) return;
        HideReference();
        to.Push(CapturePlace(row));
        Paragraphs.SelectedItem = target.Selected;
        if(_marginMode)
        {
            DrawMarginPage(target.Position==null);
            Margins.RestorePosition(target.Position);
        }
        else Reveal(target.First,target.Fraction);
        UpdateHistory();
    }
    private void Forward_Click(object sender, RoutedEventArgs e) => MoveHistory(_forward, _back);
    private void UpdateHistory()
    {
        BackButton.Visibility = Show(!_writing && _back.Count > 0);
        ForwardButton.Visibility = Show(!_writing && _forward.Count > 0);
    }

    private void OfferReturn(NotebookWindow source)
    {
        if (!source.IsLoaded || _closing || !IsVisible) return;
        _notebookOrigin = new(source);
        ReturnNote.Visibility = Visibility.Visible;
        ReturnNote.ToolTip = "回到 " + source.Book.Title + "　Esc";
    }
    private void ReturnNote_Click(object sender, RoutedEventArgs e) => ReturnToNote();
    private bool ReturnToNote()
    {
        var weak = _notebookOrigin;
        _notebookOrigin = null;
        ReturnNote.Visibility = Visibility.Collapsed;
        if (weak == null || !weak.TryGetTarget(out var source) || !source.IsLoaded) return false;
        if (source.WindowState == WindowState.Minimized) source.WindowState = WindowState.Normal;
        source.Activate();
        source.ResumeWriting();
        return true;
    }

    internal void MarkCurrent()
    {
        if (Current is not { } row || _writing) return;
        row.Mark(!row.Flagged);
        SetDirty();
        RefreshCounts();
        RefreshLinks();
        SelectLink(true);
        Notify(row.Flagged ? "已加入左侧「手动标记」，按 M 取消。" : "已取消手动标记。");
    }

    internal void QuickNote()
    {
        if (Current is not { } row || _writing) return;
        if (_pdfAvailable && row.Block.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Formula or DocumentBlockKind.Table)
        { InspectorAction("Note"); return; }
        if (row.Note != null) { Notify("这一段已有摘录，原批注已保留。按 Ctrl+D 继续写。"); return; }
        var exact = _selection.Length > 0 && row.Block.Text.Contains(_selection, StringComparison.Ordinal);
        row.SetNote(new ReadingNote(row.Block.Id,ReadingNote.Categories[0],"")
            { Excerpt = exact ? _selection : "" });
        SetDirty();
        RefreshCounts();
        RefreshLinks();
        RefreshInspector();
        Notify(exact ? "已摘录所选原句。" : "已摘录本段。按 Ctrl+D 写批注，J 继续读。");
    }

    internal void PreviewReference(ReadingParagraph? target = null)
    {
        if (Current is not { } row || _writing || _originalOnly) return;
        if (_marginMode && (_regionKey!=null || !Margins.TargetInView()))
        {
            Notify("请先点选要查看引用的原文段落。");
            return;
        }
        if (target == null && ReferenceDrawer.IsVisible) { ShowReference(_referenceIndex + 1); return; }
        _references = _connections.From(row.Block.Id).Concat(_connections.To(row.Block.Id))
            .Where(link => _byId.ContainsKey(link.TargetId)).DistinctBy(link => link.TargetId)
            .Select(link => (link,_byId[link.TargetId])).ToArray();
        if (_references.Length == 0) { Notify("本段没有可唯一定位的引文、图表或术语定义。"); return; }
        ShowReference(Math.Max(0,Array.FindIndex(_references, entry => entry.Row == target)));
    }

    private void ShowReference(int index)
    {
        if (_references.Length == 0) return;
        _referenceIndex = (index + _references.Length) % _references.Length;
        var (link, row) = _references[_referenceIndex];
        var visual = RelatedIllustration(row);
        ReferenceImage.Block = visual?.Block;
        var table = visual?.Block.Kind == DocumentBlockKind.Table && visual.Source.StartsWith('|');
        ReferenceText.Role = table || row.SourceRole == ReadingRole.Code ? ReadingRole.Code : ReadingRole.Original;
        ReferenceText.Text = table ? visual!.Source : row.Source;
        ReferenceTranslation.Text = row.Block.Translation ?? "";
        ReferenceTranslation.Visibility = Show(row.HasTranslation);
        ReferenceName.Text = $"{link.Label}　{row.Reference}";
        ReferenceName.ToolTip = link.Definition.Length > 0 ? link.Definition : ReferenceName.Text;
        ReferencePosition.Text = $"引用 {_referenceIndex+1} / {_references.Length}　Esc 收起";
        NextReference.Visibility = PrevReference.Visibility = Show(_references.Length > 1);
        ReferenceScroll.ScrollToHome();
        // 页边模式下，段落阅读面板已折叠。复用同一个预览，不移动原纸。
        var host=_marginMode ? Workspace : ReadingPane;
        if (ReferenceDrawer.Parent is System.Windows.Controls.Panel parent && parent!=host)
        {
            parent.Children.Remove(ReferenceDrawer);
            Grid.SetRow(ReferenceDrawer,_marginMode ? 0 : 3);
            Grid.SetColumn(ReferenceDrawer,_marginMode ? 1 : 0);
            Grid.SetColumnSpan(ReferenceDrawer,_marginMode ? 2 : 1);
            host.Children.Add(ReferenceDrawer);
        }
        PinReference.Visibility=Show(!_marginMode);
        var area=_marginMode ? Margins.Viewport.ActualHeight : Paragraphs.ActualHeight;
        var atBottom = _marginMode ? Margins.ActiveCenterY()>area*.5 : Current is { } active &&
            Paragraphs.ItemContainerGenerator.ContainerFromItem(active) is ListBoxItem item &&
            item.TranslatePoint(new System.Windows.Point(0,item.ActualHeight*0.5),Paragraphs).Y > area*.5;
        ReferenceDrawer.Margin=new Thickness(15,_marginMode ? 54 : 13,18,13);
        ReferenceDrawer.VerticalAlignment = atBottom ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        ReferenceDrawer.MaxHeight = Math.Clamp(area * (_marginMode ? .43 : .50),163,400);
        ReferenceDrawer.Visibility = Visibility.Visible;
    }

    private void HideReference()
    {
        ReferenceDrawer.Visibility = Visibility.Collapsed;
        ReferenceImage.Block = null;
        _references = [];
        _referenceIndex = 0;
    }

    private void ReferenceImage_Click(object sender,MouseButtonEventArgs e)
    {
        if (!ReferenceDrawer.IsVisible || ReferenceImage.Source==null) return;
        e.Handled=true;
        ReferenceAction("Open");
    }

    private void Reference_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string action }) ReferenceAction(action);
    }

    private void ReferenceAction(string action)
    {
        if (_references.Length == 0) return;
        if (action == "Next") { ShowReference(_referenceIndex + 1); return; }
        if (action == "Prev") { ShowReference(_referenceIndex - 1); return; }
        var target = _references[_referenceIndex].Row;
        HideReference();
        if (action == "Open") Jump(target);
        else if (action == "Pin") Pin(target);
    }

    internal bool DeskKey(Key key, ModifierKeys modifiers)
    {
        if (Current is not { } row || _closing || Home.IsVisible || Busy || Actions.IsVisible ||
            ScopePopup.IsOpen || ExportPopup.IsOpen || ComparePopup.IsOpen || AppearancePopup.IsOpen) return false;
        if (key == Key.Escape && ReferenceDrawer.IsVisible) { HideReference(); return true; }
        if (key == Key.Escape && _notebookOrigin != null && PageNotes.Recropping == null &&
            !PagePreview.Region.IsChecked.GetValueOrDefault() && ReturnToNote()) return true;
        if(_marginMode && key is Key.P or Key.E) return false;
        if (_writing || _originalOnly || Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } or
            PasswordBox or ComboBox or ComboBoxItem || Inspector.IsKeyboardFocusWithin && Keyboard.FocusedElement is ButtonBase)
            return false;
        if (ReferenceDrawer.IsVisible && modifiers == ModifierKeys.Shift && key == Key.R)
        { ReferenceAction("Prev"); return true; }
        if (modifiers != ModifierKeys.None) return false;
        if (ReferenceDrawer.IsVisible && key is Key.P or Key.Enter)
        { ReferenceAction(key == Key.P ? "Pin" : "Open"); return true; }
        switch (key)
        {
            case Key.J: Step(1); break;
            case Key.K: Step(-1); break;
            case Key.E: QuickNote(); break;
            case Key.M: MarkCurrent(); break;
            case Key.P: Pin(row == _pinned ? null : row); break;
            case Key.R: PreviewReference(); break;
            default: return false;
        }
        return true;
    }
}
