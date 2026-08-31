using System.Windows;
using System.Windows.Controls;
using LightTranslate.Core.Vocabulary;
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
        SearchBox.Text = string.Empty;
        _vocabularyBook.Changed += OnVocabularyBookChanged;
        Closed += (_, _) =>
            _vocabularyBook.Changed -= OnVocabularyBookChanged;
        RefreshList();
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

            HeaderCountText.Text =
                $"{_vocabularyBook.Count} 个词条";
            VocabularyList.ItemsSource = entries;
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
            EditorStatusText.Text = exception.Message;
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
                exception.Message,
                "删除失败",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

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
