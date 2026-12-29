using System.IO;
using System.Windows;
using System.Windows.Controls;
using LightTranslate.Core.Vocabulary;
using LightTranslate.Infrastructure.Storage;
using LightTranslate.Infrastructure.Vocabulary;

namespace LightTranslate.App;

public partial class VocabularyBookWindow : Window
{
    private readonly VocabularyBookService _vocabularyBook;
    private Guid? _selectedEntryId;
    private bool _isRefreshing;

    public VocabularyBookWindow(
        VocabularyBookService vocabularyBook)
    {
        _vocabularyBook = vocabularyBook ??
            throw new ArgumentNullException(nameof(vocabularyBook));
        InitializeComponent();
        if (SystemParameters.WorkArea is { Width: > 0, Height: > 0 } area)
        {
            Width = Math.Clamp(area.Width - 34, MinWidth, Width);
            Height = Math.Clamp(area.Height - 36, MinHeight, Height);
        }
        Closed += (_, _) => _speech.Dispose();
        SearchBox.Text = string.Empty;
        ShowRecoveryNotice();
        _vocabularyBook.Changed += OnVocabularyBookChanged;
        Closed += (_, _) =>
            _vocabularyBook.Changed -= OnVocabularyBookChanged;
        RefreshList();
    }

    // An empty list after a failed read looks exactly like a deleted
    // vocabulary. Say what happened and where the original went, rather than
    // letting the user believe their entries are gone.
    private void ShowRecoveryNotice()
    {
        if (_vocabularyBook.LoadStatus == StorageLoadStatus.Missing ||
            _vocabularyBook.LoadStatus == StorageLoadStatus.Loaded)
        {
            return;
        }

        RecoveryBannerText.Text =
            _vocabularyBook.LoadStatus == StorageLoadStatus.Unreadable
                ? "生词本文件当前无法读取（可能正被其他程序占用）。"
                  + "为避免覆盖原有数据，本次运行不会保存任何改动。"
                : $"生词本文件无法解析，原内容已备份到：{_vocabularyBook.LastBackupPath}";
        RecoveryBanner.Visibility = Visibility.Visible;
    }

    private void OnVocabularyBookChanged(
        object? sender,
        EventArgs e) =>
        Dispatcher.BeginInvoke(
            () => RefreshList(_selectedEntryId));

    private void RefreshList(Guid? preferredEntryId = null)
    {
        _isRefreshing = true;
        try
        {
            var search = SearchBox.Text.Trim();
            var entries = _vocabularyBook.Entries
                .Where(
                    entry => string.IsNullOrWhiteSpace(search) ||
                             Contains(entry.Term, search) ||
                             Contains(entry.Meaning, search) ||
                             Contains(entry.PartOfSpeech, search) ||
                             Contains(entry.Pronunciation, search))
                .ToArray();

            HeaderCountText.Text = search.Length == 0
                ? $"本机词库   ·   {_vocabularyBook.Count:N0} 个词条"
                : $"找到 {entries.Length:N0} 个词条   /   共 {_vocabularyBook.Count:N0} 个";
            EmptyTitle.Text = search.Length == 0 ? "尚未收藏词条" : "没有匹配的词条";
            EmptyInfo.Text = search.Length == 0 ? "在翻译卡片里点“加入生词本”" : "试试其他关键词或按 Esc 清除";
            VocabularyList.ItemsSource = entries;
            ReviewWords.IsEnabled = Anki.IsEnabled = entries.Length > 0 && _review is null;
            EmptyBookPanel.Visibility = entries.Length == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
            VocabularyList.Visibility = entries.Length == 0
                ? Visibility.Collapsed
                : Visibility.Visible;

            var entryToSelect = preferredEntryId is null
                ? entries.FirstOrDefault()
                : entries.FirstOrDefault(
                      entry => entry.Id == preferredEntryId) ??
                  entries.FirstOrDefault();
            VocabularyList.SelectedItem = entryToSelect;
            if (entryToSelect is null)
            {
                ClearEditor();
            }
        }
        finally
        {
            _isRefreshing = false;
        }

        PopulateSelectedEntry();
    }

    private void PopulateSelectedEntry()
    {
        if (VocabularyList.SelectedItem is not VocabularyEntry entry)
        {
            ClearEditor();
            return;
        }

        _selectedEntryId = entry.Id;
        NoSelectionPanel.Visibility = Visibility.Collapsed;
        EditorPanel.Visibility = Visibility.Visible;
        TermBox.Text = entry.Term;
        MeaningBox.Text = entry.Meaning;
        PartOfSpeechBox.Text = entry.PartOfSpeech;
        PronunciationBox.Text = entry.Pronunciation;
        MetadataText.Text =
            $"加入时间：{entry.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm}  ·  " +
            $"最近修改：{entry.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
        EditorStatusText.Text = string.Empty;
    }

    private void SpeakTerm_Click(object sender, RoutedEventArgs args)
    {
        if (!_speech.Speak(TermBox.Text)) EditorStatusText.Text = "没有可用的本机语音。";
    }

    private void ClearEditor()
    {
        _selectedEntryId = null;
        NoSelectionPanel.Visibility = Visibility.Visible;
        EditorPanel.Visibility = Visibility.Collapsed;
    }

    private async void SaveButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (_selectedEntryId is not Guid id)
        {
            return;
        }

        SaveButton.IsEnabled = false;
        EditorStatusText.Foreground =
            (System.Windows.Media.Brush)FindResource("MutedTextBrush");
        EditorStatusText.Text = "正在保存…";
        try
        {
            var saved = await _vocabularyBook.UpdateAsync(
                id,
                new VocabularyEntryDraft(
                    TermBox.Text,
                    MeaningBox.Text,
                    PartOfSpeechBox.Text,
                    PronunciationBox.Text));
            _selectedEntryId = saved.Id;
            EditorStatusText.Foreground =
                (System.Windows.Media.Brush)FindResource("SuccessBrush");
            EditorStatusText.Text = "修改已保存";
        }
        catch (Exception exception)
        {
            EditorStatusText.Foreground =
                (System.Windows.Media.Brush)FindResource("DangerBrush");
            EditorStatusText.Text = DescribeStorageFailure(
                exception,
                "保存失败，请重试。");
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private async void DeleteButton_OnClick(
        object sender,
        RoutedEventArgs e)
    {
        if (_selectedEntryId is not Guid id ||
            VocabularyList.SelectedItem is not VocabularyEntry entry)
        {
            return;
        }

        var answer = System.Windows.MessageBox.Show(
            this,
            $"确定从生词本中删除“{entry.Term}”吗？",
            "删除生词",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            await _vocabularyBook.RemoveAsync(id);
        }
        catch (Exception exception)
        {
            System.Windows.MessageBox.Show(
                this,
                DescribeStorageFailure(
                    exception,
                    "删除失败，请重试。"),
                "删除失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    // The raw framework message is English and carries the absolute path, so
    // it must never reach the status text. Keep the mapping here in step with
    // the one the translation card uses for the same failure.
    private static string DescribeStorageFailure(
        Exception exception,
        string fallback) =>
        exception switch
        {
            // 拒绝写入时仓储已给出说明原因的中文文案，直接用。
            StorageWriteRefusedException refused => refused.Message,
            IOException or UnauthorizedAccessException =>
                "无法写入生词本文件，请检查磁盘空间或文件是否被占用。",
            // 领域校验消息本身就是给用户看的中文（重名、超长等）。压成兜底
            // 文案会让用户既不知道原因，也无法改成能通过的值。
            InvalidOperationException or ArgumentException =>
                exception.Message,
            _ => fallback
        };

    private void SearchBox_OnTextChanged(
        object sender,
        TextChangedEventArgs e)
    {
        if (SearchPlaceholder is not null)
        {
            SearchPlaceholder.Visibility =
                string.IsNullOrEmpty(SearchBox.Text)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
        if (IsInitialized)
        {
            RefreshList(_selectedEntryId);
        }
    }

    private void VocabularyList_OnSelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!_isRefreshing)
        {
            PopulateSelectedEntry();
        }
    }

    private static bool Contains(
        string value,
        string search) =>
        value.Contains(
            search,
            StringComparison.CurrentCultureIgnoreCase);
}
