using System.Windows;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Translation;
using LightTranslate.Infrastructure.Documents;
using Button = System.Windows.Controls.Button;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private IReadOnlyList<ReadingParagraph> Scope(string key)
    {
        if (Current is not { } current) return [];
        IEnumerable<ReadingParagraph> candidates = key switch
        {
            "Single" => [current],
            "Page" => _rows.Where(r => r.Anchor.Page == current.Anchor.Page),
            "Section" => _rows.Where(r => r.Anchor.SectionId == current.Anchor.SectionId),
            "Matches" => _matches.Where(link => link.AreaId == null).Select(link => link.Row),
            "Whole" => _rows,
            _ => []
        };
        return candidates.Where(row => row.CanTranslate && !HasDraft(row) &&
            (key == "Single" || !row.HasTranslation)).ToArray();
    }

    private void Translate_Click(object sender, RoutedEventArgs e)
    {
        if (Busy || Current is not { } current || _snapshot is null) return;
        void Label(Button button, string label)
        {
            var count = Scope((string)button.Tag).Count;
            button.Content = $"{label}   ·   {count} 段";
            button.IsEnabled = count > 0;
        }
        Label(SingleAction, current.HasTranslation ? "重译本段" : "翻译本段");
        if(_marginMode && _regionKey!=null)
        {
            SingleAction.Content="翻译圈选文字";
            SingleAction.IsEnabled=PendingSource().Length is >0 and <=8000 && _pendingArea?.DraftImage==null;
        }
        if (_marginMode && Margins.TextSelection!=null && !Margins.InlineSelection)
        {
            SingleAction.Content="查译所选文字";
            SingleAction.IsEnabled=ExcerptRequested!=null;
        }
        else if (_marginMode && !Margins.TargetInView())
        {
            SingleAction.Content="请先点选段落或框选文字";
            SingleAction.IsEnabled=false;
        }
        Label(SectionAction, "翻译本节");
        Label(PageAction, "翻译本页");
        Label(MatchesAction, "翻译左栏结果");
        Label(WholeAction, _rows.Any(r => r.HasTranslation) ? "补译全文" : "翻译全文");
        SectionAction.Visibility = Show(current.Anchor.SectionId.Length > 0);
        PageAction.Visibility = Show(_snapshot.Layout.Kind == DocumentKind.Pdf);
        MatchesAction.Visibility = Show(Navigation.IsVisible && _filter != ReadingFilter.Outline);
        var options = _services.Options();
        SendHint.Text = _marginMode && Margins.TextSelection!=null
            ? $"查译只使用选文与命中词对。批量翻译会向 {options.Model} 发送原文、标题、小节和命中词对。"
            : _marginMode && _regionKey!=null
            ? $"圈译仅发送框内文字和命中词对给 {options.Model}。批量翻译还会发送标题和小节，跳过已译段落。"
            : $"将原文、标题、小节及命中词对发给 {options.Model}。批量翻译跳过已译段落。";
        ScopePopup.IsOpen = true;
    }

    private async void Scope_Click(object sender, RoutedEventArgs e)
    {
        ScopePopup.IsOpen = false;
        if (sender is FrameworkElement { Tag: string key })
        {
            if (_marginMode && key=="Single" && Margins.TextSelection!=null && !Margins.InlineSelection) { PaperTextAction("Lookup"); return; }
            if(_marginMode && _regionKey!=null && key=="Single") await TranslateAreaAsync(); else await TranslateAsync(key);
        }
    }

    private bool ReadyForModel(bool review = false)
    {
        if (LocalOnly) { Notify("当前是本机研读，翻译与提问请使用完整版轻译。"); return false; }
        if (!string.IsNullOrWhiteSpace((review ? _services.Assistant.Reviewer : _services.Options()).ApiKey)) return true;
        Notify("请先在设置中配置翻译模型和 API Key，保存后可直接重试。", true);
        _services.LaunchTool("Settings");
        return false;
    }

    private string _retryNote="";

    private IProgress<DocumentRetry> TrackRetry(CancellationTokenSource task,bool area=false) =>
        new Progress<DocumentRetry>(retry=>
        {
            if (_closing || _task!=task || task.IsCancellationRequested) return;
            var reason=retry.Reason switch
            {
                TranslationFailureKind.RateLimited => "服务限流",
                TranslationFailureKind.StreamInterrupted => "连接中断",
                TranslationFailureKind.Timeout => "响应超时",
                TranslationFailureKind.NetworkUnavailable => "网络暂不可用",
                _ => "请求未完成"
            };
            var round=$"{retry.Number}/{retry.Limit}";
            var hint=retry.DelayMilliseconds>0
                ? $"{reason}，约 {retry.DelayMilliseconds/1000d:0.#} 秒后重试（{round}）。Esc 停止。"
                : $"正在重试（{round}）。Esc 停止。";
            if (area) _marginError=hint;
            else _retryNote=hint;
            Notify(hint);
            if (_marginMode) DrawMarginPage(false);
        });

    internal async Task TranslateAsync(string key)
    {
        if (Busy || _snapshot is null || !DraftsReady()) return;
        var scope = Scope(key);
        if (scope.Count == 0) { Notify("此范围内没有需要翻译的段落。"); return; }
        if (scope.Count==1 && Core.Selection.QuickSelection.IsSensitive(scope[0].Source))
        {
            Notify("本段可能含有凭据，本次未发送。可在本机阅读或先移除再译。",true);
            return;
        }
        if (!ReadyForModel()) return;
        if (key == "Single" && scope[0].IsRevised &&
            System.Windows.MessageBox.Show(this, "本段已有手动修订。用新的模型译文替换吗？",
                "重译本段", MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) return;

        using var task = _task = new CancellationTokenSource();
        _translating = true;
        var originals = scope.ToDictionary(row => row.Block.Id, row => row.Block);
        var index = scope.ToDictionary(row => row.Block.Id);
        var layout = Snapshot().Layout;
        var model = _services.Options().Model;
        var terms = _terms.ToArray();
        var preview = scope.Count == 1 ? new CoalescingTranslationProgress(Dispatcher, text =>
        {
            if (_closing || _task != task || task.IsCancellationRequested) return;
            var row=scope[0];
            row.Preview(text);
            if(_marginMode && !Margins.UpdatePreview(row.Block.Id,row.DisplayTranslation))
                DrawMarginPage(false);
        }) : null;
        UpdateControls();
        Notify($"正在翻译 {scope.Count} 段 · {model} · 仅发送原文、标题、小节和命中术语。");
        var progress = new Progress<DocumentStatusUpdate>(update =>
        {
            if (_closing || task != _task || !index.TryGetValue(update.Block.Id, out var row)) return;
            var block = update.Block;
            if (block.Status == DocumentBlockStatus.Failed && originals[block.Id].Translation is not null)
                block = originals[block.Id] with { FailureMessage = block.FailureMessage };
            row.Update(block, terms, row.IsRevised);
            if (block.Status == DocumentBlockStatus.Done && _tracked) PlanSave(true);
            if (row == Current) RefreshInspector();
            if(_marginMode && row.Anchor.Page == Margins.CurrentPage) DrawMarginPage(false);
            var p = update.Progress;
            Notify($"翻译中   {p.Total - p.Pending} / {p.Total} 段    ·    {p.Failed} 段失败    ·    {model}");
        });

        try
        {
            var result = await _services.Translator.TranslateSelectionAsync(layout,
                index.Keys.ToHashSet(StringComparer.Ordinal), terms, progress, task.Token, preview,
                scope.Count==1 ? TrackRetry(task) : null);
            if (_closing) return;
            var updated = (result.Layout ?? layout).Blocks
                .Where(b => index.ContainsKey(b.Id)).ToDictionary(b => b.Id);
            var completed = 0;
            foreach (var row in scope)
            {
                var was = originals[row.Block.Id];
                var block = updated.GetValueOrDefault(was.Id, was);
                var changed = block.Status == DocumentBlockStatus.Done &&
                    string.IsNullOrWhiteSpace(block.FailureMessage) && !ReferenceEquals(block, was);
                if (changed)
                {
                    completed++;
                    row.PreviousVersion = was;
                    row.PreviousWasRevised = row.IsRevised;
                    row.Draft = null;
                }
                row.Update(block, terms, !changed && row.IsRevised);
            }
            if (completed > 0) SetDirty();
            if (completed > 0 && _mode == DocumentViewMode.SourceOnly) BothModes.IsChecked = true;
            var review = scope.Count(row => row.HasProblem);
            var summary = result.Message.Length > 0 ? result.Message :
                $"已完成 {completed} 段翻译" + (review == 0 ? "。" : $"，其中 {review} 段存在差异，请核对。");
            Notify(summary, review > 0 || result.Message.Length > 0);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            foreach (var row in scope.Where(row => row.Block.Status == DocumentBlockStatus.Translating))
                row.Update(originals[row.Block.Id], terms, row.IsRevised);
            if (!_closing) Notify("翻译中断，可补译剩余段落。", true);
        }
        finally
        {
            _translating = false;
            _retryNote="";
            _task = null;
            if (!_closing)
            {
                UpdateControls();
                RefreshCounts();
                RefreshLinks();
                UpdateHeader();
                if (_marginMode) DrawMarginPage(false);
            }
        }
    }

    private async void InspectorAction(string action)
    {
        if (Current is not { } row) return;
        switch (action)
        {
            case "Refresh": RefreshInspector(); break;
            case "Research": await ChoosePadAsync(); break;
            case "Matrix": await ShowMatrixAsync(); break;
            case "Pin": Pin(row); break;
            case "ShowPeer":
                if (row.Note?.OtherPaper is { } peer) ShowPeer(peer);
                break;
            case "ShowEvidence":
                if (row.Note?.RelatedBlockId is { Length: > 0 } id && _byId.TryGetValue(id, out var related)) Pin(related);
                break;
            case "Translate": await TranslateAsync("Single"); break;
            case "Original": Copy(row.Source, "已复制原文。"); break;
            case "Copy":
                var note = row.Note ?? new ReadingNote(row.Block.Id, "摘录", "");
                var output = ReadingNoteWriter.Write(Snapshot() with { Notes = [note], Glossary = [], Annotations = [] });
                Copy(output, "已复制带出处的 Markdown 摘录。");
                break;
            case "Note" when _pdfAvailable && row.Block.Kind is DocumentBlockKind.Table or DocumentBlockKind.Figure or DocumentBlockKind.Formula:
                await CaptureBlockAsync(row);
                break;
            case "Note":
            case "SaveAnswer":
                ShowInspector();
                Inspector.AddNote(action == "SaveAnswer");
                Notify("已加入本文摘录。Ctrl+S 可保存研读文件。");
                break;
            case "SeeNotes":
                ShowNavigation();
                Search.Clear();
                RunSearch();
                FilterNotes.IsChecked = true;
                break;
            case "Terms": Inspector.TermsTab.IsChecked = true; break;
            case "FromSelection":
                if (_selection.Length is > 0 and <= 96 && !_selection.Any(char.IsControl) &&
                    row.Block.Text.Contains(_selection, StringComparison.Ordinal))
                {
                    Inspector.SourceTerm.Text = _selection;
                    Inspector.TargetTerm.Text = _terms.FirstOrDefault(t =>
                        t.Source.Equals(_selection, StringComparison.OrdinalIgnoreCase))?.Target ?? "";
                }
                break;
            case "SaveTerm": SaveTerm(); break;
            case "ShareTerms":
                PublishTerms?.Invoke(_terms.ToArray());
                Notify(_terms.Count == 0 ? "已清空临时划词术语。" :
                    $"已为本次划词和中译英指定 {_terms.Count} 个译名，退出轻译自动清除。");
                break;
            case "Proofread": await ProofreadAsync(row); break;
            case "ExportNotes": await ChooseOutputAsync("Notes"); break;
            case "Apply": Revise(row, false); break;
            case "Undo": Revise(row, true); break;
            case "Ask": await AskAsync(row); break;
            case "Quote":
                if (row.Answer is { Quote.Length: > 0 } answer)
                {
                    if (_mode == DocumentViewMode.TranslationOnly) BothModes.IsChecked = true;
                    row.SetDisplay(_mode, _scale, answer.Quote);
                    Jump(row);
                    Notify("引句已在本段原文中逐字匹配。请核对它是否足以支持回答。");
                }
                break;
        }
    }

    private void Revise(ReadingParagraph row, bool undo)
    {
        if (Busy) return;
        if (undo)
        {
            if (row.PreviousVersion is not { } previous) return;
            row.Update(previous, _terms, row.PreviousWasRevised);
            row.PreviousVersion = null;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(row.Draft)) { Notify("请先填写译文。", true); return; }
            row.PreviousVersion = row.Block;
            row.PreviousWasRevised = row.IsRevised;
            row.Update(row.Block with
            {
                Status = DocumentBlockStatus.Done, Translation = row.Draft.Trim(), FailureMessage = ""
            }, _terms, true);
            if (_mode == DocumentViewMode.SourceOnly) BothModes.IsChecked = true;
        }
        row.Draft = null;
        row.DraftWarning = "";
        SetDirty();
        RefreshCounts();
        RefreshLinks();
        RefreshInspector();
        UpdateHeader();
        Notify(undo ? "已还原上版译文。" : "已应用修订，阅读与导出均使用更新后的译文。");
    }

    private void SaveTerm()
    {
        if (Busy) return;
        if (!GlossaryEntry.TryCreate(Inspector.SourceTerm.Text, Inspector.TargetTerm.Text, out var entry) ||
            entry is null)
        {
            Notify("原文术语和译名均需填写，每项最多 96 个字符，且不能包含换行。", true);
            return;
        }
        var index = _terms.FindIndex(item => item.Source.Equals(entry.Source, StringComparison.OrdinalIgnoreCase));
        if (index >= 0 && _terms[index] == entry)
        {
            QueueUsages(false);
            Notify("本文已指定相同译名，未改动原有译文。");
            return;
        }
        if (index >= 0) _terms[index] = entry;
        else if (_terms.Count >= 100) { Notify("每篇文档最多指定 100 个术语。", true); return; }
        else _terms.Add(entry);
        RefreshTerms();
        QueueUsages(false);
        Notify("已指定译名。新请求会带上命中的词对，已有译文不会自动改写。");
    }

    private void TermAction(GlossaryEntry term, string action)
    {
        if (action == "Find")
        {
            ShowInspector();
            Inspector.TermsTab.IsChecked = true;
            Inspector.SourceTerm.Text = term.Source;
            Inspector.TargetTerm.Text = term.Target;
            QueueUsages(false);
            ShowNavigation();
            FilterAll.IsChecked = true;
            Search.Text = term.Source;
            RunSearch();
            if (_matches.Length > 0) Jump(_matches[0].Row);
            else Notify("本篇没有匹配的段落。");
        }
        else if (!Busy && _terms.Remove(term))
        {
            RefreshTerms();
            QueueUsages(false);
            Notify("已从本文术语中移除该词对。");
        }
    }

    private void RefreshTerms()
    {
        SetDirty();
        foreach (var row in _rows) row.Update(row.Block, _terms, row.IsRevised);
        RefreshCounts();
        RefreshInspector();
        RefreshLinks();
    }

    private bool _proofreading;

    internal async Task ProofreadAsync(ReadingParagraph row)
    {
        if (Busy || LocalOnly || !row.HasTranslation || !row.CanTranslate ||
            row.Draft is not null || !ReadyForModel(review: true)) return;
        using var task = _task = new CancellationTokenSource();
        _proofreading = true;
        UpdateControls();
        Notify("正在精校" + row.Reference + "，初译保持不变。");
        try
        {
            var result = await _services.Assistant.ReviewAsync(row.Block, _terms.ToArray(), task.Token);
            if (_closing || task.IsCancellationRequested) return;
            if (result.Text == row.Block.Translation)
            {
                Notify("模型没有提出改动。请自行核实事实与语境。");
                return;
            }
            row.Draft = result.Text;
            PlanSave(true);
            row.DraftWarning = result.Warning.Length > 0 ? result.Warning :
                "这是精校建议。对照正文后点“应用修订”才会替换原译。";
            Notify(row.Reference + "的精校草稿已就绪，可在“核对”中审阅。", !result.CanApply);
            if (Current == row) Inspector.ReviewTab.IsChecked = true;
        }
        catch (OperationCanceledException) { Notify("已停止精校。"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notify(ex is TranslationException failure ? failure.UserMessage : "精校未完成，已保留原译文。", true);
        }
        finally
        {
            _task = null;
            _proofreading = false;
            if (!_closing) UpdateControls();
        }
    }

    internal async Task AskAsync(ReadingParagraph row)
    {
        if (_asking == row) { _task?.Cancel(); return; }
        if (Busy || !row.CanTranslate) return;
        if (string.IsNullOrWhiteSpace(row.Question))
        {
            Inspector.Question.Focus();
            Inspector.AskStatus.Text = "请输入问题，或选择一个上方的示例。";
            return;
        }
        if (!ReadyForModel()) return;
        using var task = _task = new CancellationTokenSource();
        _asking = row;
        UpdateControls();
        Notify("正在解读" + row.Reference + " · 只发送本段原文与问题。");
        try
        {
            var answer = await _services.Assistant.AskAsync(row.Block, row.Question, task.Token);
            if (_closing) return;
            row.Answer = answer;
            Notify(row.Reference + (answer.Quote.Length > 0
                ? "的回答已就绪 · 引句已匹配，解释仍需核实。"
                : "的回答已就绪 · 未匹配到原句。"), answer.Quote.Length == 0);
        }
        catch (OperationCanceledException) { Notify("提问已取消。"); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Notify(ex switch
            {
                TranslationException issue => issue.UserMessage,
                InvalidOperationException problem => problem.Message,
                _ => "提问失败，请检查当前模型和网络。"
            }, true);
        }
        finally
        {
            _task = null;
            _asking = null;
            if (!_closing) UpdateControls();
        }
    }
}
