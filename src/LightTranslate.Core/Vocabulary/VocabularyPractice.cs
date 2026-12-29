using System.Text;

namespace LightTranslate.Core.Vocabulary;

/// <summary>针对筛选词条的当次自测。答错的本轮再来，不在词库里写入复习分数。</summary>
public sealed class VocabularyPractice(IEnumerable<VocabularyEntry> entries)
{
    private readonly Queue<VocabularyEntry> _remaining = new(entries);
    public int Learned { get; private set; }
    public int Repeated { get; private set; }
    public int Remaining => _remaining.Count;
    public VocabularyEntry? Current => _remaining.TryPeek(out var entry) ? entry : null;
    public bool Revealed { get; private set; }

    public void Reveal() => Revealed = Current is not null;

    public void Rate(bool remembered)
    {
        if (!Revealed || !_remaining.TryDequeue(out var entry)) return;
        if (remembered) Learned++;
        else { _remaining.Enqueue(entry); Repeated++; }
        Revealed = false;
    }

    public static string ExportForAnki(IEnumerable<VocabularyEntry> entries)
    {
        var result = new StringBuilder("#separator:tab\n#html:false\n");
        foreach (var item in entries)
        {
            var detail = string.Join("  ", new[] { item.Pronunciation, item.PartOfSpeech, item.Meaning }
                .Where(value => !string.IsNullOrWhiteSpace(value)));
            result.Append(OneLine(item.Term)).Append('\t').Append(OneLine(detail)).Append('\n');
        }
        return result.ToString();
    }

    private static string OneLine(string text) => string.Join(' ',
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
