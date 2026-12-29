using LightTranslate.Core.Vocabulary;

namespace LightTranslate.App;

public sealed class VocabularyAddRequestedEventArgs(
    VocabularyEntryDraft draft) : EventArgs
{
    public VocabularyEntryDraft Draft { get; } = draft;
}
