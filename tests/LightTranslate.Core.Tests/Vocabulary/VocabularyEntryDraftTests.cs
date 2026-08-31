using LightTranslate.Core.Translation;
using LightTranslate.Core.Vocabulary;

namespace LightTranslate.Core.Tests.Vocabulary;

public sealed class VocabularyEntryDraftTests
{
    [Fact]
    public void FromWord_CollectsMeaningsPartsOfSpeechAndPronunciation()
    {
        var definition = new WordDefinition(
            "record",
            "/ˈrekɔːd/",
            [
                new WordSense("n.", ["记录", "唱片"]),
                new WordSense("v.", ["记录"])
            ]);

        var draft = VocabularyEntryDraft.FromWord(
            "record",
            definition);

        Assert.Equal("record", draft.Term);
        Assert.Equal("记录；唱片", draft.Meaning);
        Assert.Equal("n. / v.", draft.PartOfSpeech);
        Assert.Equal("/ˈrekɔːd/", draft.Pronunciation);
    }

    [Fact]
    public void TryFromPhrase_CreatesShortPhraseDraft()
    {
        var draft = VocabularyEntryDraft.TryFromPhrase(
            "  take   part in ",
            "参加");

        Assert.NotNull(draft);
        Assert.Equal("take part in", draft.Term);
        Assert.Equal("参加", draft.Meaning);
        Assert.Equal("短语", draft.PartOfSpeech);
        Assert.Empty(draft.Pronunciation);
    }

    [Fact]
    public void TryFromPhrase_RejectsLongSelections()
    {
        var draft = VocabularyEntryDraft.TryFromPhrase(
            string.Join(' ', Enumerable.Repeat("word", 13)),
            "长段落");

        Assert.Null(draft);
    }
}
