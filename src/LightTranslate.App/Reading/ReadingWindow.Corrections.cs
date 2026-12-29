using System.Windows;
using LightTranslate.Core.Geometry;
using MessageBox = System.Windows.MessageBox;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    // 只在当前阅读窗口保留人工改过的框。未确认前不截取图片，不进历史、索引、存档和导出。
    private sealed record Correction(MarginPassage Area, int Cursor, double? Top, bool? Left, bool Pinned);
    private readonly List<Correction> _corrections = [];
    private bool _areaEdited;
    private bool HasCorrection => _areaEdited && _pendingArea is { } area && !string.IsNullOrWhiteSpace(area.Source);

    private static bool SameRegion(ScreenRect a, ScreenRect b) =>
        a.OverlapRatio(b)>.96 && Math.Min(a.Area,b.Area)>.95*Math.Max(a.Area,b.Area);

    private void SetAside(MarginPassage area, bool rotating)
    {
        if (!HasCorrection) return;
        var draft=new Correction(area,Margins.RegionText.CaretIndex,
            _marginPositions.TryGetValue(area.Key,out var y)?y:null,
            _leftMargins.TryGetValue(area.Key,out var left)?left:null,
            _expandedMargins.Contains(area.Key));
        if (rotating) _corrections.Insert(0,draft);
        else _corrections.Add(draft);
        UpdateCorrectionButton();
        Notify($"已暂存第 {area.Page} 页的圈选校正，仅在本次阅读中保留。");
    }

    private void UpdateCorrectionButton()
    {
        var count=_corrections.Count;
        RestoreSelection.Visibility=Show(_marginMode && count>0);
        RestoreSelection.IsEnabled=!Busy;
        if (count==0) return;
        RestoreSelection.Content=count==1?"找回校正":$"找回校正 · {count}";
        RestoreSelection.ToolTip=$"回到第 {_corrections[^1].Area.Page} 页。只恢复到编辑框，不自动翻译。";
    }

    private void RestoreSelection_Click(object sender, RoutedEventArgs args) =>
        RestoreCorrection(_corrections.Count-1);

    private void RestoreCorrection(int index)
    {
        if (_closing || Busy || !_marginMode || index<0 || index>=_corrections.Count) return;
        var draft=_corrections[index];
        _corrections.RemoveAt(index);
        ClearRegion(true);
        var area=_pendingArea=draft.Area;
        _regionKey=area.Key;
        _areaEdited=true;
        if (draft.Top is { } top) _marginPositions[area.Key]=top;
        if (draft.Left is { } left) _leftMargins[area.Key]=left;
        if (draft.Pinned) _expandedMargins.Add(area.Key);
        SelectOwner(area.Page,area.Bounds);
        UpdateCorrectionButton();
        DrawMarginPage(true);
        Margins.RegionText.Focus();
        Margins.RegionText.CaretIndex=Math.Clamp(draft.Cursor,0,Margins.RegionText.Text.Length);
        Notify($"已找回第 {area.Page} 页的校正。点“写笔记”保留，或按 Ctrl+Enter 翻译。");
    }

    private bool MayLeaveCorrections()
    {
        var count=_corrections.Count+(HasCorrection?1:0);
        if (count==0) return true;
        return MessageBox.Show(this,
            $"还有 {count} 处圈选校正仅在当前窗口中保留。离开会放弃这些文字。仍要继续吗？\n若要保留，请选“否”，回到页边译注找回校正，再点“写笔记”。",
            "轻译 · 未保存的校正",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)==MessageBoxResult.Yes;
    }
}
