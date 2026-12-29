using System.Text.RegularExpressions;

namespace LightTranslate.Core.Translation;

public static class LatexRenderPolicy
{
    private static readonly Regex SpacingCommand = new(
        @"\\(qquad|quad|enspace|thinspace)\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex EquationTag = new(
        @"\\tag(\*)?\s*\{([^{}]*)\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // 只转换显示副本；复制和笔记始终保留模型返回的标准 LaTeX。
    public static string Prepare(string latex)
    {
        // 该渲染器支持 thin space，但不认识 quad/qquad 和 AMS 的 tag。
        latex = EquationTag.Replace(latex, match =>
            @"\,\,\,\,\,\,\text{" +
            (match.Groups[1].Success ? match.Groups[2].Value : "(" + match.Groups[2].Value + ")") + "}");
        latex = SpacingCommand.Replace(latex, match => string.Concat(Enumerable.Repeat(@"\,",
            match.Groups[1].Value switch { "qquad" => 12, "quad" => 6, "enspace" => 3, _ => 1 })));
        foreach (var (environment, left, right) in new[]
        {
            ("matrix", "", ""),
            ("pmatrix", @"\left(", @"\right)"),
            ("bmatrix", @"\left[", @"\right]"),
            ("Bmatrix", @"\left\{", @"\right\}"),
            ("vmatrix", @"\left|", @"\right|"),
            ("Vmatrix", @"\left\Vert", @"\right\Vert")
        })
        {
            latex = latex.Replace($@"\begin{{{environment}}}", left + @"\matrix{",
                    StringComparison.Ordinal)
                .Replace($@"\end{{{environment}}}", "}" + right, StringComparison.Ordinal);
        }
        return latex
            .Replace(@"\begin{cases}", @"\cases{", StringComparison.Ordinal)
            .Replace(@"\end{cases}", "}", StringComparison.Ordinal)
            .Replace(@"\begin{aligned}", @"\begin{align}", StringComparison.Ordinal)
            .Replace(@"\end{aligned}", @"\end{align}", StringComparison.Ordinal)
            .Replace(@"\begin{equation}", "", StringComparison.Ordinal)
            .Replace(@"\end{equation}", "", StringComparison.Ordinal)
            .Replace(@"\begin{equation*}", "", StringComparison.Ordinal)
            .Replace(@"\end{equation*}", "", StringComparison.Ordinal);
    }
}
