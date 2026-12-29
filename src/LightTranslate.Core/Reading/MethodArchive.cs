namespace LightTranslate.Core.Reading;

// 和独立笔记一起保存讲解，避免重开论文重复请求。档案不包含配置、密钥或整篇正文。
public sealed record MethodArchive(string Overview, string Talk, string Caution, bool WithImage,
    IReadOnlyList<ArchivedStep> Steps, string LastTitle)
{
    public static MethodArchive Capture(MethodLesson lesson, string lastTitle) =>
        new(lesson.Overview, lesson.Talk, lesson.Caution, lesson.WithImage,
            lesson.Steps.Select(s => new ArchivedStep(s.Title, s.Question, s.Answer, s.Source?.BlockId,
                s.Quote, s.Label?.Id, s.Label?.Text)).ToArray(), lastTitle);

    public MethodLesson? Restore(MethodGuide guide)
    {
        if (Steps == null || Steps.Count is < 1 or > 8) return null;
        var items = new List<MethodStep>();
        foreach (var step in Steps)
        {
            if (step == null || string.IsNullOrWhiteSpace(step.Title) || string.IsNullOrWhiteSpace(step.Answer)) return null;
            var source = guide.Sources.FirstOrDefault(s => s.BlockId == step.BlockId &&
                !string.IsNullOrWhiteSpace(step.Quote) && s.Source.Contains(step.Quote, StringComparison.Ordinal));
            var node = guide.Labels.FirstOrDefault(l => l.Id == step.LabelId && l.Text == step.Label);
            items.Add(new(step.Title, step.Question, step.Answer, source, source == null ? "" : step.Quote, node));
        }
        return new(Overview, items, Talk, Caution, true, WithImage);
    }
}

public sealed record ArchivedStep(string Title, string Question, string Answer, string? BlockId, string Quote,
    int? LabelId, string? Label);
