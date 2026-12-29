using System.Text.RegularExpressions;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Text;

namespace LightTranslate.Core.Translation;

/// <summary>高风险语义的可解释提示。只检查原文出现的线索，不将缺少提示等同于译文正确。</summary>
public static class FidelityCheck
{
    private static readonly Regex Negative = Words(@"no|never|neither|nor|without|not|cannot|failed to|lack of|unable to|unlikely|didn't|wasn't|isn't|couldn't|doesn't|don't");
    private static readonly Regex Uncertain = Words(@"may|might|could|possibly|possible|suggests?|suggested|potentially|likely|appears?|seems?|tentatively");
    private static readonly Regex Association = Words(@"associated with|association|correlat(?:ion|ed|es|e)|linked to");
    private static readonly Regex Causal = Words(@"caus(?:es?|ed|al|ation)|lead[s]? to|result(?:s|ed)? in");
    private static readonly Regex Gain = Words(@"increase[ds]?|increasing|rose|higher|improved|outperformed|greater|exceeded");
    private static readonly Regex Loss = Words(@"decrease[ds]?|decreasing|fell|lower|declined|worse|reduced|dropped");
    private static readonly Regex NonSignificant = Words(@"not (?:statistically )?significant|no (?:statistically )?significant|non-significant|nonsignificant|did not reach (?:statistical )?significance");
    private static readonly Regex ChineseNegative = Pattern(@"未|不|没|无|否认|缺[乏失]|排除|阴性|难以|并非|非显著");
    private static readonly Regex ChineseUncertain = Pattern(@"可能|提示|或许|或可|有望|似乎|推测|倾向|初步|疑似|可以|表明|可见|有潜力|有助于|可[以能]");
    private static readonly Regex ChineseAssociation = Pattern(@"相关|关联|联系");
    private static readonly Regex ChineseCausal = Pattern(@"导致|引起|造成|致使|因果|归因于");
    private static readonly Regex ChineseGain = Pattern(@"升高|增长|上升|提高|提升|高于|优于|大于|改善|增加|超过");
    private static readonly Regex ChineseLoss = Pattern(@"降低|下降|下跌|减少|低于|小于|劣于|减小|下调|衰减|退化");

    private static Regex Pattern(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static Regex Words(string pattern) => Pattern(@"\b(?:" + pattern + @")\b");

    public static IReadOnlyList<string> Inspect(string original, string? translated,
        TranslationDirection direction = TranslationDirection.EnglishToChinese)
    {
        if (string.IsNullOrWhiteSpace(original) || string.IsNullOrWhiteSpace(translated)) return [];
        var english = direction == TranslationDirection.EnglishToChinese ? original : translated;
        var chinese = direction == TranslationDirection.EnglishToChinese ? translated : original;
        var reverse = direction == TranslationDirection.ChineseToEnglish;
        var issues = new List<string>();
        bool Missing(bool inEnglish, bool inChinese) => reverse ? inChinese && !inEnglish : inEnglish && !inChinese;
        if (Missing(Negative.IsMatch(english), ChineseNegative.IsMatch(chinese)))
            issues.Add("否定范围可能丢失，请核对否定词所限定的对象。");
        if (Missing(Uncertain.IsMatch(english), ChineseUncertain.IsMatch(chinese)))
            issues.Add("原文存在不确定性，请核对译文的语气强度。");
        if (Missing(Association.IsMatch(english) && !Causal.IsMatch(english),
                    ChineseAssociation.IsMatch(chinese) && !ChineseCausal.IsMatch(chinese)) &&
            (reverse ? Causal.IsMatch(english) : ChineseCausal.IsMatch(chinese)))
            issues.Add("相关性可能被译成因果关系。");
        if (NonSignificant.IsMatch(english) &&
            (chinese.Contains("没有差异", StringComparison.Ordinal) ||
             chinese.Contains("完全相同", StringComparison.Ordinal) ||
             chinese.Contains("证明等效", StringComparison.Ordinal)) &&
             !chinese.Contains("显著", StringComparison.Ordinal) && !chinese.Contains("统计学", StringComparison.Ordinal))
            issues.Add("未达显著性与证明没有差异含义不同。");
        var higher = Gain.IsMatch(english);
        var lower = Loss.IsMatch(english);
        var gain = ChineseGain.IsMatch(chinese);
        var loss = ChineseLoss.IsMatch(chinese);
        if (higher != lower && gain != loss && higher != gain)
            issues.Add("升降或组间比较方向可能相反。");
        if (Missing(english.Contains("percentage point", StringComparison.OrdinalIgnoreCase),
                chinese.Contains("百分点", StringComparison.Ordinal)))
            issues.Add("请区分百分点与相对百分比。");
        if (Missing(english.Contains("cannot rule out", StringComparison.OrdinalIgnoreCase) ||
                english.Contains("cannot be excluded", StringComparison.OrdinalIgnoreCase) ||
                english.Contains("cannot exclude", StringComparison.OrdinalIgnoreCase),
                chinese.Contains("不能排除", StringComparison.Ordinal) ||
                chinese.Contains("不可排除", StringComparison.Ordinal) ||
                chinese.Contains("无法排除", StringComparison.Ordinal) ||
                chinese.Contains("不排除", StringComparison.Ordinal)))
            issues.Add("请核对“不能排除”的含义，不宜译为已排除或已确诊。");
        if (original.Length >= 180 && translated.Length < original.Length * (reverse ? 0.35 : 0.12))
            issues.Add("译文异常短，可能存在漏译。");
        return issues;
    }

    public static IReadOnlyList<string> VerifyRevision(string original, string revised,
        TranslationDirection direction, IReadOnlyList<GlossaryEntry> terms)
    {
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(revised)) return ["精校结果为空。"];
        var glossary = direction == TranslationDirection.EnglishToChinese ? terms :
            terms.Select(t => new GlossaryEntry(t.Target, t.Source)).ToArray();
        var review = TranslationReview.Compare(original, revised, glossary);
        if (review.OnlyInSource.Count + review.OnlyInTranslation.Count > 0)
            warnings.Add("数值、比较符、常见单位或引文编号仍有出入。");
        if (review.TermDifferences.Count > 0) warnings.Add("没有使用指定译名。");
        var formulas = MathTextParser.Parse(original).Where(p => p.Kind != MathTextKind.Text).Select(p => p.Content);
        foreach (var formula in formulas)
        {
            if (revised.Contains(formula, StringComparison.Ordinal)) continue;
            warnings.Add("原公式未被逐字保留。");
            break;
        }
        if (original.Length >= 25 && revised.Equals(original, StringComparison.OrdinalIgnoreCase))
            warnings.Add("结果与原文相同。");
        warnings.AddRange(Inspect(original, revised, direction));
        return warnings;
    }
}
