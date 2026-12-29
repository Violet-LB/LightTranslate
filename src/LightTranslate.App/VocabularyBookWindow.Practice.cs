using System.IO;
using System.Windows;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Button = System.Windows.Controls.Button;
using LightTranslate.Core.Vocabulary;

namespace LightTranslate.App;

public partial class VocabularyBookWindow
{
    private readonly LocalSpeech _speech = new();
    private VocabularyPractice? _review;

    private void StartPractice_Click(object sender, RoutedEventArgs e) =>
        BeginPractice(VocabularyList.Items.OfType<VocabularyEntry>().ToArray());

    internal void BeginPractice(IReadOnlyList<VocabularyEntry> entries)
    {
        if (entries.Count == 0) return;
        _review = new VocabularyPractice(entries);
        VocabularyBody.Visibility = Visibility.Collapsed;
        ReviewWords.IsEnabled = Anki.IsEnabled = false;
        PracticeHost.Visibility = Visibility.Visible;
        RenderQuestion();
        RevealButton.Focus();
    }

    private void RenderQuestion()
    {
        if (_review is not { } review) return;
        var word = review.Current;
        HeaderCountText.Text = $"本轮复习   ·   {review.Learned + review.Remaining:N0} 个词条";
        PracticeProgress.Text = $"已掌握 {review.Learned}    待复习 {review.Remaining}    重温 {review.Repeated}";
        PracticeTerm.Text = word?.Term ?? "这一轮已完成";
        PracticeDetail.Text = word is null ? "本次复习不会改写生词本。" :
            review.Revealed ? string.Join("  ", word.Pronunciation, word.PartOfSpeech, word.Meaning) :
            "先回忆这个词的意思，再查看释义。";
        RevealButton.Visibility = word is not null && !review.Revealed ? Visibility.Visible : Visibility.Collapsed;
        RateButtons.Visibility = review.Revealed ? Visibility.Visible : Visibility.Collapsed;
        Pronounce.Visibility = word is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Vocabulary_KeyDown(object sender, KeyEventArgs args)
    {
        if (_review is null)
        {
            if (Keyboard.Modifiers == ModifierKeys.Control && args.Key == Key.F)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                args.Handled = true;
            }
            else if (args.Key == Key.Escape && SearchBox.IsKeyboardFocused)
            {
                SearchBox.Clear();
                args.Handled = true;
            }
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || args.IsRepeat) return;
        var operation = args.Key switch
        {
            Key.Escape => EndReview,
            Key.Space when RevealButton.IsVisible => RevealButton,
            Key.D1 or Key.NumPad1 when RateButtons.IsVisible => Again,
            Key.D2 or Key.NumPad2 when RateButtons.IsVisible => Know,
            _ => null
        };
        if (operation is null) return;
        args.Handled = true;
        operation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private void Practice_Click(object sender, RoutedEventArgs e)
    {
        if (_review is not { } review || sender is not FrameworkElement { Tag: string tag }) return;
        _speech.Stop();
        switch (tag)
        {
            case "Speak":
                if (review.Current is { } word && !_speech.Speak(word.Term))
                    PracticeProgress.Text = "没有可用的本机语音。";
                return;
            case "Reveal": review.Reveal(); break;
            case "Again": review.Rate(false); break;
            case "Know": review.Rate(true); break;
            case "Done":
                PracticeHost.Visibility = Visibility.Collapsed;
                VocabularyBody.Visibility = Visibility.Visible;
                _review = null;
                var count = VocabularyList.Items.Count;
                ReviewWords.IsEnabled = Anki.IsEnabled = count > 0;
                HeaderCountText.Text = SearchBox.Text.Trim().Length == 0
                    ? $"本机词库   ·   {_vocabularyBook.Count:N0} 个词条"
                    : $"找到 {count:N0} 个词条   /   共 {_vocabularyBook.Count:N0} 个";
                SearchBox.Focus();
                return;
        }
        RenderQuestion();
    }

    private async void Anki_Click(object sender, RoutedEventArgs e)
    {
        var words = VocabularyList.Items.OfType<VocabularyEntry>().ToArray();
        if (words.Length == 0) return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = "轻译生词本.txt", DefaultExt = ".txt", Filter = "Anki 制表符文本|*.txt",
            Title = $"导出筛选结果中的 {words.Length} 条生词（明文）", AddToRecent = false, OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            await File.WriteAllTextAsync(dialog.FileName, VocabularyPractice.ExportForAnki(words));
            HeaderCountText.Text = $"已导出 {words.Length} 词";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            HeaderCountText.Text = "写入失败";
        }
    }
}
