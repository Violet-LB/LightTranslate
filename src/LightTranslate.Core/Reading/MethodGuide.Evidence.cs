using System.Text.RegularExpressions;
using LightTranslate.Core.Documents;

namespace LightTranslate.Core.Reading;

public sealed partial class MethodGuide
{
    private sealed record Candidate(DocumentBlock Block, ReadingAnchor Anchor, bool Mention, int MethodWeight,
        int Focus, int Chapter, string ChapterTitle);
    private static readonly Regex ChapterStart = Pattern(@"^\s*(?:\d{1,2}|[ivx]{1,5})(?:[.、]\s*[^\d\s]|\s+\S)");
    private static readonly Regex Subsection = Pattern(@"^\s*\d{1,2}\.\d+");
    private static readonly Regex EndMatter = Pattern(
        @"^\s*(?:\d+\.?\s+)?(?:references|bibliography|appendix|supplementary materials?|acknowledg[e]?ments?|参考文献|致谢|附录)\b");
    private sealed record Phase(string Title, string Prompt, Regex Cue, bool Methods = true);

    private static readonly Regex ProofSection = Pattern(
        @"\b(?:theorem|lemma|proof|proposition|corollary|derivation|assumptions?)\b|定理|引理|证明|命题|推导|基本假设");
    private static readonly Regex Equation = Pattern(@"(?:\$[^$]{2,}\$|\\(?:sum|frac|begin|theta|alpha)|[a-zA-Z0-9)]\s*(?:=|≤|≥|∝)\s*\S)");
    private static readonly Phase[] Theory =
    [
        new("问题", "作者希望证明什么？这个问题为什么值得研究？",
            Pattern(@"\b(?:problem|question|challenge|purpose|goal|aim|investigate)\b|问题|困难|目的|旨在|研究目标"), false),
        new("条件", "有哪些假设和记号？去掉哪条条件，下面的推导就不再成立？",
            Pattern(@"\b(?:assume|assuming|assumptions?|given|suppose|satisfying|define|let)\b|假设|设定|给定|令|定义|当且仅当|满足")),
        new("关键推导", "从哪条已知关系出发？写下中间一步，并指出用到的条件。",
            Pattern(@"\b(?:lemma|proof|applying|substituting|inequality|derive|follows from|by definition)\b|引理|证明|推导|代入|不等式|可得|根据定义|由此")),
        new("结论", "定理究竟保证了什么？把存在、唯一和必然分开。",
            Pattern(@"\b(?:theorem|proposition|corollary|we prove|therefore|we show|conclude)\b|定理|命题|推论|因此|故而|结论|我们证明")),
        new("适用边界", "能否给出一个不满足条件的例子？原文是否给出反例或限制？",
            Pattern(@"\b(?:counterexample|limitation[s]?|does not hold|only if|fails?|cannot|restricted)\b|反例|局限|限制|不成立|不能|仅当|失效"), false)
    ];

    private static readonly Regex Population = Pattern(@"\b(?:participants?|cohort|population|data sources?)\b|纳入|受试者|样本来自|数据来源");

    private static readonly Phase[] Phases =
    [
        new("问题", "作者想解决什么？以前的做法卡在哪里？",
            Pattern(@"\b(?:problem|challenge|motivat\w*|existing|previous|limitation|however|despite|remains?|suffer\w*|fail\w*)\b|问题|挑战|现有|不足|然而|难以"), false),
        new("输入", "从图的起点开始。模型或算法实际拿到了什么？",
            Pattern(@"\b(?:given|inputs?|receives?|takes? (?:a|the|an)|starting|initial (?:state|input|question|response|diagnosis|answer)|we first|begins? with|observations?|we (?:consider|define)|sampled?)\b|给定|输入|初始|首先|起始|研究对象|纳入|受试者")),
        new("核心方法", "顺着图中的连线，最关键的变换是什么？为什么需要它？",
            Pattern(@"\b(?:propose\w*|introduce\w*|consists? of|comprise\w*|module[s]?|components?|stages?|encode\w*|combine\w*|transform\w*|fuse\w*|mechanism|procedure|protocol)\b|提出|由.{1,20}组成|模块|阶段|编码|融合|机制|流程")),
        new("训练与使用", "哪些操作只在训练时发生？实际使用时保留了什么？",
            Pattern(@"\b(?:train(?:ing|ed)?|optim[iz]+e\w*|loss|objective|fine tun\w*|fine-tun\w*|inference|test time|at test)\b|训练|损失|目标函数|微调|推理阶段|测试时")),
        new("输出", "图的终点得到什么？它如何变成最终答案或判断？",
            Pattern(@"\b(?:outputs?|predictions?|generates? (?:the |a |an )?(?:final|output|response|answer)|decodes?|returns?|final (?:prediction|result|output|answer)|yields?|decisions?|metrics?|we measure)\b|输出|预测|生成|解码|最终|得到|判断")),
        new("验证", "哪组对照或消融能检验这一步？结论适用到哪里？",
            Pattern(@"\b(?:ablation|compared? (?:with|to)|baseline[s]?|outperform\w*|remove\w*|without|benchmark[s]?|experiment[s]?|evaluation|assess\w*)\b|消融|实验结果|对照|相比|基线|去掉|评估"), false)
    ];

    public static MethodGuide Build(DocumentLayout layout, MethodFigure? figure, IReadOnlyList<DiagramLabel> labels,
        CancellationToken token = default, PaperLinks? links = null)
    {
        token.ThrowIfCancellationRequested();
        var blocks = ReadingGuide.VisibleBlocks(layout);
        var anchors = ReadingGuide.Index(blocks).ToArray();
        var caption = figure?.Caption;
        var mentions = new HashSet<string>(StringComparer.Ordinal);
        if (caption != null)
        {
            links ??= new PaperLinks(blocks, token);
            foreach (var link in links.To(caption.Id).Where(l => l.Label.StartsWith("提及 图 ", StringComparison.Ordinal)))
                mentions.Add(link.TargetId);
        }
        var keys = DiagramLabel.Terms(caption?.Text ?? "");
        var candidates = new List<Candidate>();
        var formulae = new List<DocumentBlock>();
        var method = false;
        var chapter = 0;
        var chapterTitle = "";
        var excluded = false;
        var selectedPage = figure?.Page ?? 0;
        for (var i = 0; i < blocks.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var block = blocks[i];
            var a = anchors[i];
            if (block.Kind == DocumentBlockKind.Heading)
            {
                // 不让书目中误识别成小节的会议名称和附录里的同名术语挤掉正文方法。
                if (EndMatter.IsMatch(block.Text) && (selectedPage == 0 || block.PageNumber > selectedPage)) break;
                if (ChapterStart.IsMatch(block.Text) || !Subsection.IsMatch(block.Text) &&
                    (MethodSection.IsMatch(a.Section) || Results.IsMatch(a.Section) || Later.IsMatch(a.Section)))
                {
                    chapter++;
                    chapterTitle = a.Section;
                    excluded = Later.IsMatch(chapterTitle);
                    method = MethodSection.IsMatch(chapterTitle);
                }
                if (MethodSection.IsMatch(a.Section)) { method = true; excluded = false; }
            }
            if (!excluded && block.Kind == DocumentBlockKind.Formula &&
                !string.IsNullOrWhiteSpace(block.Text) && Equation.IsMatch(block.Text)) formulae.Add(block);
            if (block.Kind is not (DocumentBlockKind.Abstract or DocumentBlockKind.Body or
                DocumentBlockKind.ListItem or DocumentBlockKind.Quote) || block.Text.Length < 12 ||
                !ReadingGuide.CanTranslate(block) || excluded || Later.IsMatch(a.Section)) continue;
            var focus = Math.Min(6, DiagramLabel.Score(block.Text, keys));
            var cited = mentions.Contains(block.Id);
            if (cited) focus += 12;
            if (figure?.Page == block.PageNumber) focus++;
            var weight = MethodSection.IsMatch(a.Section) ? 6 : method ? 3 : 0;
            candidates.Add(new(block, a, cited, weight, focus, chapter, chapterTitle));
        }

        var captionKeys = DiagramLabel.Terms(ReadingGuide.Snippet(caption?.Text ?? "", length: 145));
        var chapterRanks = candidates.Where(c => c.MethodWeight > 0 || c.Mention)
            .GroupBy(c => c.Chapter).Select(g => new
            {
                Chapter = g.Key,
                Rank = g.Max(c => c.MethodWeight + (c.Mention ? 12 : 0) + c.Focus / 2) +
                    DiagramLabel.Score(g.First().ChapterTitle, captionKeys) * 7 +
                    g.Max(c => DiagramLabel.Score(c.Anchor.Section, keys)) * 2
            }).OrderByDescending(g => g.Rank).ToArray();
        // 无图时没有指定要解释的章节，需跨节寻找输入、主要推导与结果。
        var primary = figure == null ? null : chapterRanks.FirstOrDefault()?.Chapter;
        var methodText = primary == null ? candidates : candidates.Where(c => c.Chapter == primary).ToList();

        var passages = new List<MethodPassage>();
        MethodPassage Add(DocumentBlock block, string kind, Regex? cue = null)
        {
            var prior = passages.FirstOrDefault(e => e.BlockId == block.Id);
            if (prior != null) return prior;
            var i = Array.FindIndex(anchors, a => a.Id == block.Id);
            var section = i < 0 ? "" : anchors[i].Section;
            var passage = new MethodPassage(passages.Count + 1, block.Id, block.PageNumber, i + 1,
                ReadingGuide.Snippet(section, length: 72), Slice(block.Text, cue, 800), block.Translation ?? "", kind);
            passages.Add(passage);
            return passage;
        }

        if (caption != null) Add(caption, "图注");
        var summary = candidates.FirstOrDefault(c => c.Block.Kind == DocumentBlockKind.Abstract);
        if (summary != null) Add(summary.Block, "摘要");
        foreach (var c in candidates.Where(c => c.Mention).OrderByDescending(c => c.MethodWeight + c.Focus).Take(2))
            Add(c.Block, "正文提图");

        var local = new List<MethodStep>();
        var used = new HashSet<string>();
        var proofCount = candidates.Count(c => ProofSection.IsMatch(c.Anchor.Section) || ProofSection.IsMatch(c.Block.Text));
        var theory = figure == null && proofCount >= 2 && proofCount * 5 >= candidates.Count;
        foreach (var phase in theory ? Theory : Phases)
        {
            token.ThrowIfCancellationRequested();
            var pool = phase.Methods ? methodText : candidates;
            var best = pool.MaxBy(c => Score(c, phase, used));
            MethodPassage? source = null;
            if (best != null && Score(best, phase, used) > 0)
            {
                used.Add(best.Block.Id);
                source = Add(best.Block, phase.Title, phase.Cue);
            }
            if (phase.Title == "核心方法" && caption != null && source == null) source = passages[0];
            if (source == null && phase.Title == "训练与使用") continue;
            var quote = source == null ? "" : Slice(source.Source, phase.Cue, 265);
            var answer = source == null ? "在提取到的正文中没有找到明确依据，先保留这个问题。" :
                source.Translation.Length > 0 ? ReadingGuide.Snippet(source.Translation, length: 250) : "";
            var prompt = figure != null ? phase.Prompt : phase.Title switch
            {
                "输入" => "研究对象、数据或输入分别是什么？纳入条件有哪些？",
                "核心方法" => "按作者叙述的次序，前一步得到什么，下一步怎样使用它？",
                "输出" => "最终产生了什么结果或判断？作者怎样定义它？",
                _ => phase.Prompt
            };
            local.Add(new(phase.Title, prompt, answer, source, quote, MatchLabel(labels, quote)));
        }

        if (figure == null)
        {
            if (local.Count(s => s.Source != null) <= 1 && candidates.Count >= 2)
            {
                // 综述和论述性文章可能完全没有“输入/输出”。沿真实小节走读，不虚构模型流程。
                local.Clear();
                var sections = candidates.DistinctBy(c => c.Anchor.SectionId).ToList();
                foreach (var c in (sections.Count > 1 ? sections : candidates).Take(6))
                {
                    var source = Add(c.Block, "章节线索");
                    var heading = c.Anchor.Section.Length > 0 && sections.Count > 1 ?
                        ReadingGuide.Snippet(c.Anchor.Section, length: 32) : $"正文要点 {local.Count + 1}";
                    local.Add(new(heading, "这一节主张什么？用的证据是什么？它和上一节有什么关系？",
                        ReadingGuide.Snippet(source.Translation, length: 220), source, Slice(source.Source, null, 265)));
                }
            }
            var equation = formulae.FirstOrDefault() ??
                candidates.FirstOrDefault(c => c.MethodWeight > 0 && Equation.IsMatch(c.Block.Text))?.Block;
            if (equation != null && local.Count < 7 && passages.Count < 12)
            {
                var source = Add(equation, "公式依据", Equation);
                local.Insert(Math.Min(3, local.Count), new("公式与符号",
                    "逐个解释等式中的量。哪一项能改变结果？代一个简单数值试试看。", "",
                    source, Slice(source.Source, Equation, 280)));
            }
        }

        // 给读者留下核对限制条件和图中专有词的依据，避免只选到摘要和图注。
        var limit = candidates.FirstOrDefault(c => c.Anchor.IsLimitation);
        if (limit != null && passages.Count < 12) Add(limit.Block, "局限");
        foreach (var c in candidates.Where(c => c.MethodWeight > 0 || c.Mention)
            .OrderByDescending(c => (c.Chapter == primary ? 16 : 0) + c.Focus + c.MethodWeight +
                Math.Min(5, DiagramLabel.Score(c.Anchor.Section, keys)) * 2))
        {
            if (passages.Count >= 12) break;
            Add(c.Block, "方法正文");
        }
        if (passages.Count == 0 && candidates.Count > 0) Add(candidates[0].Block, "正文");
        var intro = caption ?? summary?.Block;
        var overview = intro == null ? "" : ReadingGuide.Snippet(
            string.IsNullOrWhiteSpace(intro.Translation) ? intro.Text : intro.Translation, length: 230);
        return new MethodGuide(figure, passages.ToArray(), labels.ToArray(), new(overview, local));
    }

    private static int Score(Candidate c, Phase phase, HashSet<string> used)
    {
        var b = c.Block;
        var summary = b.Kind == DocumentBlockKind.Abstract;
        var cue = phase.Cue.IsMatch(b.Text) || phase.Title == "输入" && Population.IsMatch(b.Text);
        var evidence = phase.Title == "验证" && (c.Anchor.HasData || Results.IsMatch(c.Anchor.Section));
        if (!cue && !evidence && !(summary && phase.Title == "问题") &&
            !(phase.Title == "核心方法" && (c.Mention || c.MethodWeight > 0))) return 0;
        var score = (cue ? 10 : 3) + Math.Min(c.Focus, 10) + (phase.Methods ? c.MethodWeight : 0);
        if (phase.Title == "问题" && summary) score += 16;
        if (phase.Title != "问题" && summary) score -= 3;
        if (evidence) score += 5;
        if (phase.Title == "验证")
        {
            if (Results.IsMatch(c.Anchor.Section)) score += 5;
            if (c.Anchor.HasData && cue) score += 6;
            if (b.Text.Contains("ablation", StringComparison.OrdinalIgnoreCase) || b.Text.Contains("消融")) score += 9;
        }
        if (phase.Title == "输入" && (b.Text.Contains("input", StringComparison.OrdinalIgnoreCase) ||
            b.Text.Contains("给定") || b.Text.StartsWith("We define", StringComparison.OrdinalIgnoreCase))) score += 8;
        if (phase.Title == "输出" && (b.Text.Contains("output", StringComparison.OrdinalIgnoreCase) ||
            b.Text.Contains("输出") || c.Anchor.Section.Contains("metrics", StringComparison.OrdinalIgnoreCase))) score += 8;
        if (char.IsLower(b.Text[0])) score -= 5;
        if (phase.Title == "训练与使用" && phase.Cue.IsMatch(c.Anchor.Section)) score += 6;
        if (phase.Title == "输入" && c.Anchor.Section.Contains("formulation", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (phase.Methods && Results.IsMatch(c.Anchor.Section) && !c.Mention) score -= 6;
        if (used.Contains(b.Id)) score -= 7;
        return score;
    }

    // 截取连续原文，绝不拼接省略后的两段作为引句。
    private static string Slice(string text, Regex? cue, int limit)
    {
        if (text.Length <= limit) return text.Trim();
        var hit = cue?.Match(text);
        var center = hit is { Success: true } ? hit.Index : 0;
        var start = Math.Max(0, center - limit / 3);
        for (var i = center - 1; i >= start; i--)
            if ("。！？\n".Contains(text[i]) || text[i] == '.' && char.IsWhiteSpace(text[i + 1]))
            { start = i + 1; break; }
        while (start > 0 && char.IsAsciiLetterOrDigit(text[start]) && char.IsAsciiLetterOrDigit(text[start - 1]))
            start--;
        if (char.IsLowSurrogate(text[start]) && start > 0) start--;
        var end = Math.Min(text.Length, start + limit);
        if (end < text.Length)
        {
            var minimum = Math.Max(center + 1, start + limit / 3);
            for (var i = end - 1; i >= minimum; i--)
                if ("。！？!?".Contains(text[i]) || text[i] == '.' && char.IsWhiteSpace(text[i + 1]))
                { end = i + 1; break; }
            var last = end;
            while (last > minimum && char.IsAsciiLetterOrDigit(text[last]) && char.IsAsciiLetterOrDigit(text[last - 1]))
                last--;
            if (last > minimum) end = last;
            if (char.IsLowSurrogate(text[end])) end--;
        }
        return text[start..end].Trim();
    }

    public IReadOnlyList<MethodPassage> Related(DiagramLabel label)
    {
        var terms = DiagramLabel.Terms(label.Text);
        return Sources.Select(source => (source, matches: DiagramLabel.Score(source.Source, terms)))
            .Where(x => x.matches > 0)
            .OrderByDescending(x => x.matches * 6 +
                (x.source.Source.Contains(label.Text, StringComparison.OrdinalIgnoreCase) ? 7 : 0) +
                (x.source.Kind is "图注" or "摘要" ? 0 : 5) +
                (x.source.Section.Contains(label.Text, StringComparison.OrdinalIgnoreCase) ? 9 : 0))
            .Take(3).Select(x => x.source).ToArray();
    }

    private static DiagramLabel? MatchLabel(IReadOnlyList<DiagramLabel> labels, string text) =>
        labels.Where(label => label.Text.Length is >= 3 and <= 44 &&
                text.Contains(label.Text, StringComparison.OrdinalIgnoreCase) &&
                DiagramLabel.Score(text, DiagramLabel.Terms(label.Text)) > 0)
            .OrderByDescending(label => label.Text.Length).FirstOrDefault();
}
