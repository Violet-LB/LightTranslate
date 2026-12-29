using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private CancellationTokenSource? _usageSearch;
    private TermUse[] _uses = [];
    private bool _onlyProblems;
    private int _usagePage;
    private const int PageOfUses = 3;

    private void ConnectConcordance()
    {
        Inspector.SourceTerm.TextChanged += (_,_) => { _onlyProblems = false; QueueUsages(); };
        Inspector.TargetTerm.TextChanged += (_,_) => QueueUsages();
        Inspector.TermsTab.Checked += (_,_) => QueueUsages(false);
        Inspector.TermsTab.Unchecked += (_,_) => _usageSearch?.Cancel();
        Inspector.OnlyMismatches.Click += (_,_) => { _onlyProblems = !_onlyProblems; _usagePage = 0; RenderUses(); };
        Inspector.MoreUsage.Click += (_,_) => { _usagePage++; RenderUses(); };
        Inspector.PrevUsage.Click += (_,_) => { _usagePage--; RenderUses(); };
        Inspector.UnlockTerm.Click += (_,_) =>
        {
            if (Busy) return;
            if (_terms.FirstOrDefault(item => string.Equals(item.Source,Inspector.SourceTerm.Text.Trim(), StringComparison.OrdinalIgnoreCase)) is { } existing)
                TermAction(existing,"Remove");
        };
        Inspector.ClearTerm.Click += (_,_) =>
        {
            Inspector.SourceTerm.Clear();
            Inspector.TargetTerm.Clear();
            Inspector.SourceTerm.Focus();
        };
        Closed += (_,_) => _usageSearch?.Cancel();
    }

    private async void QueueUsages(bool wait = true)
    {
        _usageSearch?.Cancel();
        var query = Inspector.SourceTerm.Text.Trim();
        var want = Inspector.TargetTerm.Text.Trim();
        _usagePage = 0;
        _uses = [];
        Inspector.ClearTerm.Visibility = Show(query.Length > 0 || want.Length > 0);
        var active = query.Length > 0 && Inspector.TermsTab.IsChecked == true;
        Inspector.Usages.Visibility = Show(active);
        var locked = _terms.FirstOrDefault(item => string.Equals(query,item.Source,StringComparison.OrdinalIgnoreCase));
        Inspector.UnlockTerm.Visibility = Show(locked != null);
        Inspector.SaveTerm.Content = locked == null ? "指定译名" : locked.Target == want ? "已指定" : "更新本文译名";
        Inspector.Examples.Children.Clear();
        Inspector.UsagePages.Visibility = Inspector.OnlyMismatches.Visibility = Visibility.Collapsed;
        if (!active || _closing) return;
        Inspector.UsageCount.Text = "在本文查找…";
        using var cts = new CancellationTokenSource();
        _usageSearch = cts;
        var token = cts.Token;
        try
        {
            if (wait) await Task.Delay(145,token);
            token.ThrowIfCancellationRequested();
            var blocks = _rows.Select(r => r.Block).ToArray();
            var matches = await Task.Run(() => TermConcordance.Find(blocks,query,want,token),token);
            if (token.IsCancellationRequested || _closing || _usageSearch != cts) return;
            _uses = matches;
            RenderUses();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { if (_usageSearch == cts) _usageSearch = null; }
    }

    private void RenderUses()
    {
        var count = _uses.Length;
        var alternate = _uses.Count(u => !u.Exact);
        var mismatch = _uses.Count(u => u.Different);
        if (mismatch == 0) _onlyProblems = false;
        Inspector.UsageCount.Text = count == 0 ? "本文没有匹配的原句。" :
            $"{count - alternate} 段命中" + (alternate > 0 ? $"　相近词形 {alternate} 段" : "") +
            (mismatch > 0 ? $"　译名有出入 {mismatch} 段" : "");
        Inspector.OnlyMismatches.Visibility = Show(mismatch > 0);
        Inspector.OnlyMismatches.Content = _onlyProblems ? "显示全部" : "只看差异";
        var list = _onlyProblems ? _uses.Where(u => u.Different).ToArray() : _uses;
        var pages = (list.Length + PageOfUses - 1) / PageOfUses;
        _usagePage = Math.Clamp(_usagePage,0,Math.Max(0,pages-1));
        Inspector.UsagePages.Visibility = Show(pages > 1);
        Inspector.UsagePage.Text = $"{_usagePage+1} / {pages}";
        Inspector.MoreUsage.IsEnabled = _usagePage+1 < pages;
        Inspector.PrevUsage.IsEnabled = _usagePage > 0;
        Inspector.Examples.Children.Clear();
        foreach (var sample in list.Skip(_usagePage*PageOfUses).Take(PageOfUses))
        {
            if (sample.Index < 0 || sample.Index >= _rows.Count) continue;
            var row = _rows[sample.Index];
            var box = new StackPanel();
            var header = new TextBlock
            {
                Text = row.Reference + (!sample.Exact ? "　相近词形" : sample.Different ? "　核对译名" :
                    sample.Translation.Length == 0 ? "　尚无译文" : ""),
                FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,0,0,4)
            };
            header.SetResourceReference(TextBlock.ForegroundProperty, sample.Different ? "ReaderSun" : "ReaderAccent");
            box.Children.Add(header);
            var line = new TextBlock { FontSize = 13.6, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 62, TextTrimming = TextTrimming.CharacterEllipsis };
            line.SetResourceReference(TextBlock.FontFamilyProperty,"BookText");
            var at = sample.Original.IndexOf(sample.Form, StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
            {
                line.Inlines.Add(new Run(sample.Original[..at]));
                var hit = new Run(sample.Original.Substring(at,sample.Form.Length)) { FontWeight = FontWeights.Bold };
                hit.SetResourceReference(TextElement.ForegroundProperty, "ReaderSun");
                line.Inlines.Add(hit);
                line.Inlines.Add(new Run(sample.Original[(at+sample.Form.Length)..]));
            }
            else line.Text = sample.Original;
            box.Children.Add(line);
            if (sample.Translation.Length > 0)
                box.Children.Add(new TextBlock { Style = (Style)FindResource("Quiet"), Text = sample.Translation,
                    Margin = new Thickness(0,3,0,0), MaxHeight = 42, LineHeight = 20, TextTrimming = TextTrimming.CharacterEllipsis });
            var jump = new Button { Style = (Style)FindResource("Bare"), Content = box, Padding = new Thickness(4,7,6,8),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = $"{sample.Original}\n{sample.Translation}\n定位到{row.Reference}，Alt+← 返回" };
            jump.Click += (_,_) => Jump(row);
            Inspector.Examples.Children.Add(jump);
        }
    }
}
