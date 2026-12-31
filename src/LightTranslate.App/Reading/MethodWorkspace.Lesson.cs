using System.Windows;
using System.Windows.Controls;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using ComboBox = System.Windows.Controls.ComboBox;
using System.Windows.Input;
using LightTranslate.Core.Reading;
using Button = System.Windows.Controls.Button;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TextBox = System.Windows.Controls.TextBox;

namespace LightTranslate.App;

public partial class MethodWorkspace
{
    private readonly Dictionary<string, string> _attempts = [];
    private string AttemptKey => GroupKey + "/" + _index + "/" + WritingStep.Title;

    private void Attempt_Changed(object sender, TextChangedEventArgs e)
    {
        if (!Ready || !Testing || AppendAttempt == null) return;
        if (string.IsNullOrWhiteSpace(Attempt.Text)) _attempts.Remove(AttemptKey);
        else _attempts[AttemptKey] = Attempt.Text;
        AppendAttempt.Visibility = Show(!Hidden && Attempt.Text.Trim().Length > 0);
    }

    private void AppendAttempt_Click(object sender, RoutedEventArgs e)
    {
        var text = Attempt.Text.Trim();
        if (!Ready || !Testing || Hidden || text.Length == 0) return;
        var value = (string.IsNullOrWhiteSpace(Memo.Text) ? "" : Memo.Text.TrimEnd() + "\n\n") + text;
        if (value.Length > Memo.MaxLength) { SaveStatus.Text = "笔记较长，请先精简"; return; }
        Memo.Text = value;
        Memo.CaretIndex = value.Length;
        Attempt.Clear();
        AttemptPanel.Visibility = Visibility.Collapsed;
        Memo.Focus();
    }

    private void ChangeLesson()
    {
        if (Lesson == null || Guide == null) return;
        _roadmap = _questions = null;
        _mapPng = null;
        _index = 0;
        _reveal = false;
        Rail.Children.Clear();
        for (var i = 0; i <= Lesson.Steps.Count; i++)
        {
            var n = i;
            var last = i == Lesson.Steps.Count;
            var title = last ? "串讲" : Lesson.Steps[i].Title;
            var button = new Button
            {
                Content = last ? "串讲" : (i + 1).ToString("00"),
                FontSize = 12,
                MinHeight = 30,
                MinWidth = last ? 49 : 34,
                Padding = new Thickness(6, 3, 6, 3),
                Margin = new Thickness(0, 1, 3, 1),
                ToolTip = title
            };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            button.Click += (_, _) => Go(n);
            Rail.Children.Add(button);
        }
        PaintRoadmap();
        Go(0);
    }

    private void PaintRoadmap()
    {
        if (_original != null || Lesson == null) return;
        var diagram = Testing && !_reveal
            ? _questions ??= MethodRoadmap.Make(Lesson, true)
            : _roadmap ??= MethodRoadmap.Make(Lesson, false);
        if (Diagram.Artwork.Source != diagram.Image)
            Diagram.ShowDiagram(diagram.Image, "正文阅读路线　·　轻译整理，非论文原图", diagram.Labels);
    }

    internal void Go(int index)
    {
        if (Lesson == null || Guide == null || Ink.IsOpen) return;
        _voice.Stop();
        _index = Math.Clamp(index, 0, Lesson.Steps.Count);
        _reveal = false;
        _node = null;
        NodeInfo.Visibility = Visibility.Collapsed;
        ShowStep();
        RestoreMemo();
    }

    private void ShowStep()
    {
        if (Lesson == null || Guide == null) return;
        var item = ActiveStep;
        foreach (var button in Rail.Children.OfType<Button>().Select((b, i) => (b, i)))
            button.b.Style = (Style)FindResource(button.i == _index ? "Action" : "Soft");
        Route.Text = Testing ? "复述练习" : Lesson.Generated
            ? Lesson.WithImage ? "看图讲解 · 模型生成" : "中文讲解 · 模型生成"
            : Lesson.Teaching ? "教学讲稿 · 本机预置" : "本机导读 · 原文线索";
        StepTitle.Text = item?.Title ?? "对着图完整讲一遍";
        if (item == null && _original == null) StepTitle.Text = "用自己的话串起来";
        Question.Text = item?.Question ?? "动机是什么？输入怎么变成输出？哪项证据最能支持这个方法？";
        MemoPanel.Visibility = Show(!Hidden);
        Attempt.IsUndoEnabled = false;
        Attempt.Text = Testing ? _attempts.GetValueOrDefault(AttemptKey, "") : "";
        Attempt.IsUndoEnabled = true;
        AttemptPanel.Visibility = Show(Testing && (Hidden || Attempt.Text.Trim().Length > 0));
        AppendAttempt.Visibility = Show(!Hidden && Attempt.Text.Trim().Length > 0);
        Reveal.Visibility = Show(Hidden);
        Response.Visibility = Show(!Hidden);
        var answer = item?.Answer ?? (Lesson.Talk.Length > 0 ? Lesson.Talk : string.Join("\n\n",
            Lesson.Steps.Select(s => s.Title + "　" + (s.Answer.Length > 0 ? s.Answer : s.Quote))));
        if (_index == 0 && (Lesson.Generated || Lesson.Teaching) && Lesson.Overview.Length > 0)
            answer = Lesson.Overview + "\n\n" + answer;
        Answer.Text = Hidden ? "" : answer;
        Answer.Visibility = Show(Answer.Text.Length > 0);
        PresentSource(item?.Source, item?.Quote ?? "");
        var info = new List<string>();
        if (_warning.Length > 0) info.Add(_warning);
        if (Lesson.Generated && item != null && item.Source == null)
            info.Add("未核对到对应原句。请对照原图和方法正文。");
        if (item == null && Lesson.Caution.Length > 0) info.Add("待核对　" + Lesson.Caution);
        if (item == null && !Lesson.Generated && !Lesson.Teaching) info.Add("以上是阅读线索，串讲时请区分论文事实和个人理解。");
        Caution.Text = string.Join("\n", info);
        Caution.Visibility = Show(info.Count > 0);
        Previous.IsEnabled = _index > 0;
        NextTitle.Text = _index >= Lesson.Steps.Count ? "从头复述" :
            _index + 1 == Lesson.Steps.Count ? "完整串讲  →" :
            Hidden ? "下一步  →" : ReadingGuide.Snippet(Lesson.Steps[_index + 1].Title, length: 18) + "  →";
        PaintRoadmap();
        var focus = _original == null
            ? (Hidden ? _questions : _roadmap)?.Labels.ElementAtOrDefault(_index) : item?.Label;
        Diagram.Highlight(focus, center: true);
        Scroll.ScrollToHome();
    }

    private void PresentSource(MethodPassage? source, string quote)
    {
        _source = source;
        Context.IsExpanded = false;
        Evidence.Visibility = Show(source != null && !Hidden);
        if (source == null || Hidden)
        {
            Quote.Text = Paragraph.Text = SourceTitle.Text = "";
            return;
        }
        SourceTitle.Text = source.Reference + (Lesson?.Generated == true && _node == null ? " · 原句匹配" : " · " + source.Kind);
        SourceTitle.ToolTip = source.Section;
        Quote.Text = quote;
        Paragraph.Text = source.Source + (source.Translation.Length > 0 ? "\n\n已有译文\n" + source.Translation : "");
        Context.Visibility = Show(quote != source.Source || source.Translation.Length > 0);
    }

    internal void SelectNode(DiagramLabel label)
    {
        if (Guide == null || Lesson == null || Ink.IsOpen) return;
        if (_original == null)
        {
            if (label.Id >= 1 && label.Id <= Lesson.Steps.Count) Go(label.Id - 1);
            return;
        }
        var matched = Lesson.Steps.ToList().FindIndex(s => s.Label?.Id == label.Id);
        if (matched >= 0 && matched != _index) Go(matched);
        _node = label;
        Diagram.Highlight(label);
        NodeName.Text = label.Text + (label.FromOcr ? " · OCR" : "");
        NodeInfo.Visibility = Visibility.Visible;
        AskNode.Visibility = Show(OnlineEnabled && !Hidden);
        var source = Guide.Related(label).FirstOrDefault();
        var note = label.Gloss();
        Definition.Text = Hidden ? "它接收什么，处理之后交给谁？试着说一遍。" :
            (note.Length > 0 ? "一般含义　" + note + "\n" : "") +
            (source == null ? "在当前原文片段中未找到明确的同名说明。" :
                "相关原文 · " + source.Reference + "\n" + ReadingGuide.Snippet(source.Source, label.Text, 164));
        Scroll.ScrollToHome();
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Go(_index - 1);
    private void Next_Click(object sender, RoutedEventArgs e)
    {
        if (ActiveStep != null) Go(_index + 1);
        else { Practice.IsChecked = true; Go(0); }
    }
    private void Practice_Click(object sender, RoutedEventArgs e) => Go(_index);
    private void Reveal_Click(object sender, RoutedEventArgs e)
    {
        _reveal = true;
        _node = null;
        NodeInfo.Visibility = Visibility.Collapsed;
        ShowStep();
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (_source is { } source && TryClose()) SourceRequested?.Invoke(source);
    }

    private void Listen_Click(object sender, RoutedEventArgs e)
    {
        if (_voice.IsSpeaking) { _voice.Stop(); return; }
        var script = Hidden ? Question.Text : Answer.Text.Length > 0 ? Answer.Text : Quote.Text;
        if (!_voice.Speak(script)) SaveStatus.Text = "本机朗读不可用";
    }

    internal void HandleKey(KeyEventArgs e)
    {
        if (Ink.IsOpen) { Ink.HandleKey(e); return; }
        if (e.Key == Key.Tab || e.Key == Key.System && e.SystemKey == Key.F4) return;
        if (Figures.IsDropDownOpen) return;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (ConfirmPanel.IsVisible) CancelSend_Click(this, e);
            else if (_voice.IsSpeaking) _voice.Stop();
            else TryClose();
            return;
        }
        if (ConfirmPanel.IsVisible) return;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S)
        {
            e.Handled = true;
            SaveExplicit();
            return;
        }
        if (Keyboard.FocusedElement is TextBox or ComboBox || !Ready) return;
        if (Keyboard.FocusedElement is MathTextView && (Keyboard.Modifiers & ModifierKeys.Control) != 0) return;
        if (Keyboard.FocusedElement is ButtonBase && e.Key is Key.Space or Key.Enter) return;
        switch (e.Key)
        {
            case Key.Left or Key.PageUp: Go(_index - 1); break;
            case Key.Right or Key.PageDown: Go(_index + 1); break;
            case Key.Space when Hidden: Reveal_Click(this, e); break;
            case Key.E: (Hidden ? Attempt : Memo).Focus(); break;
            case Key.Up or Key.Down: return;
            default: Diagram.HandleKey(e); return;
        }
        e.Handled = true;
    }
}
