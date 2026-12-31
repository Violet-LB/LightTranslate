using System.Text;
using System.Text.RegularExpressions;

namespace LightTranslate.Core.Translation;

public static class LatexRenderPolicy
{
    private static readonly Regex Command = new(@"\\[a-zA-Z]+\*?",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Norm = new(@"\\(left|right)\s*\\\|",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex ArrayColumns = new(@"\\begin\{array\}\s*\{[clr\s]+\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Label = new(@"\\label\{[a-zA-Z0-9:. _/-]+\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex SizedDelimiter = new(@"\\(?:big|Big|bigg|Bigg)(?:l|r|m)?\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LabelledArrow = new(@"\\x(right|left)arrow(?:\[\])?\{([^{}]+)\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Dictionary<char, string> Symbols = new()
    {
        ['α'] = "alpha",
        ['β'] = "beta",
        ['γ'] = "gamma",
        ['Γ'] = "Gamma",
        ['δ'] = "delta",
        ['Δ'] = "Delta",
        ['ε'] = "varepsilon",
        ['ϵ'] = "epsilon",
        ['ζ'] = "zeta",
        ['η'] = "eta",
        ['θ'] = "theta",
        ['Θ'] = "Theta",
        ['ι'] = "iota",
        ['κ'] = "kappa",
        ['λ'] = "lambda",
        ['Λ'] = "Lambda",
        ['μ'] = "mu",
        ['ν'] = "nu",
        ['ξ'] = "xi",
        ['Ξ'] = "Xi",
        ['π'] = "pi",
        ['Π'] = "Pi",
        ['ρ'] = "rho",
        ['σ'] = "sigma",
        ['Σ'] = "Sigma",
        ['τ'] = "tau",
        ['υ'] = "upsilon",
        ['φ'] = "varphi",
        ['ϕ'] = "phi",
        ['Φ'] = "Phi",
        ['χ'] = "chi",
        ['ψ'] = "psi",
        ['Ψ'] = "Psi",
        ['ω'] = "omega",
        ['Ω'] = "Omega",
        ['≤'] = "le",
        ['≥'] = "ge",
        ['≠'] = "neq",
        ['×'] = "times",
        ['±'] = "pm",
        ['∞'] = "infty",
        ['≈'] = "approx",
        ['∈'] = "in",
        ['∉'] = "notin",
        ['∂'] = "partial",
        ['∫'] = "int",
        ['∑'] = "sum",
        ['∏'] = "prod",
        ['∇'] = "nabla",
        ['→'] = "to",
        ['←'] = "leftarrow",
        ['⇒'] = "Rightarrow",
        ['⇔'] = "Leftrightarrow",
        ['·'] = "cdot",
        ['∥'] = "Vert",
        ['‖'] = "Vert",
        ['⊤'] = "top",
        ['⊥'] = "bot",
        ['∝'] = "propto",
        ['∼'] = "sim",
        ['∪'] = "cup",
        ['∩'] = "cap",
        ['⊂'] = "subset",
        ['⊆'] = "subseteq",
        ['∅'] = "emptyset"
    };

    private static readonly Regex SpacingCommand = new(
        @"\\(qquad|quad|enspace|thinspace)\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex EquationTag = new(
        @"\\tag(\*)?\s*\{([^{}]*)\}",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    // 只转换显示副本；复制和笔记始终保留模型返回的标准 LaTeX。
    public static string Prepare(string latex)
    {
        latex = NormalizeUnicode(latex);
        // \left\| 在 WpfMath 中会退化成单线，必须在一般命令转换之前明确指明双线。
        latex = Norm.Replace(latex, match => @"\" + match.Groups[1].Value + @"\Vert ");
        latex = Label.Replace(latex, "");
        latex = SizedDelimiter.Replace(latex, "");
        latex = ArrayColumns.Replace(latex, @"\matrix{").Replace(@"\end{array}", "}", StringComparison.Ordinal);
        latex = LabelledArrow.Replace(latex, match =>
            @"\overset{" + match.Groups[2].Value + @"}{\long" + match.Groups[1].Value + "arrow}");
        latex = Command.Replace(latex, match => match.Value switch
        {
            @"\dfrac" or @"\tfrac" => @"\frac",
            @"\tbinom" or @"\dbinom" => @"\binom",
            @"\lVert" or @"\rVert" => @"\Vert",
            @"\lvert" or @"\rvert" => @"\vert",
            @"\operatorname" or @"\operatorname*" or @"\rm" => @"\mathrm",
            @"\mathbbm" or @"\mathds" => @"\mathbb",
            @"\textbf" => @"\mathbf",
            @"\textit" => @"\mathit",
            @"\substack" => @"\matrix",
            @"\stackrel" => @"\overset",
            @"\mapsto" => @"\text{↦}",
            @"\coloneqq" => @"\text{≔}",
            @"\vdots" => @"\text{⋮}",
            @"\ddots" => @"\text{⋱}",
            @"\iddots" => @"\text{⋰}",
            @"\Longrightarrow" => @"\text{⟹}",
            @"\Longleftarrow" => @"\text{⟸}",
            @"\longrightarrow" => @"\text{⟶}",
            @"\longleftarrow" => @"\text{⟵}",
            @"\longleftrightarrow" => @"\text{⟷}",
            @"\Longleftrightarrow" => @"\text{⟺}",
            @"\middle" or @"\limits" or @"\nolimits" => " ",
            @"\argmax" => @"\mathrm{arg\,max}",
            @"\argmin" => @"\mathrm{arg\,min}",
            @"\displaystyle" or @"\textstyle" or @"\scriptstyle" or @"\scriptscriptstyle" => " ",
            @"\dots" => @"\ldots",
            @"\varnothing" => @"\emptyset",
            _ => match.Value
        });
        // 该渲染器支持 thin space，但不认识 quad/qquad 和 AMS 的 tag。
        latex = EquationTag.Replace(latex, match =>
            @"\,\,\,\,\,\,\text{" +
            (match.Groups[1].Success ? match.Groups[2].Value : "(" + match.Groups[2].Value + ")") + "}");
        latex = SpacingCommand.Replace(latex, match => string.Concat(Enumerable.Repeat(@"\,",
            match.Groups[1].Value switch { "qquad" => 12, "quad" => 6, "enspace" => 3, _ => 1 })));
        foreach (var (environment, left, right) in new[]
        {
            ("matrix", "", ""),
            ("smallmatrix", "", ""),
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
        foreach (var name in new[] { "align*", "split", "gather", "gather*", "gathered" })
        {
            latex = latex.Replace(@"\begin{" + name + "}", @"\begin{align}", StringComparison.Ordinal)
                .Replace(@"\end{" + name + "}", @"\end{align}", StringComparison.Ordinal);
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

    private static string NormalizeUnicode(string latex)
    {
        if (latex.All(char.IsAscii) && !latex.Contains(@"\#", StringComparison.Ordinal) &&
            !latex.Contains('@')) return latex;
        const string lowered = "₀₁₂₃₄₅₆₇₈₉₊₋₌₍₎";
        const string raised = "⁰¹²³⁴⁵⁶⁷⁸⁹⁺⁻⁼⁽⁾";
        const string basic = "0123456789+-=()";
        const string sets = "ℂℍℕℙℚℝℤ";
        var result = new StringBuilder(latex.Length);
        for (var i = 0; i < latex.Length; i++)
        {
            if (latex.AsSpan(i).StartsWith(@"\text{", StringComparison.Ordinal))
            {
                if (!Group(latex, i + 5, out var end)) return latex;
                result.Append(latex.AsSpan(i, end - i));
                i = end - 1;
            }
            else if (sets.IndexOf(latex[i]) is var at && at >= 0)
                result.Append(@"\mathbb{").Append("CHNPQRZ"[at]).Append('}');
            else if (lowered.Contains(latex[i]) || raised.Contains(latex[i]))
            {
                var sub = lowered.Contains(latex[i]);
                var source = sub ? lowered : raised;
                result.Append(sub ? "_{" : "^{");
                while (i < latex.Length && source.Contains(latex[i]))
                    result.Append(basic[source.IndexOf(latex[i++])]);
                i--;
                result.Append('}');
            }
            else if (latex.AsSpan(i).StartsWith(@"\#", StringComparison.Ordinal))
            {
                result.Append(@"\text{#}");
                i++;
            }
            else if (latex[i] == '@') result.Append(@"\text{@}");
            else if (Symbols.TryGetValue(latex[i], out var command))
                result.Append('\\').Append(command).Append(' ');
            else result.Append(latex[i] == '−' ? '-' : latex[i]);
        }
        return result.ToString();
    }

    private static bool Group(string text, int start, out int end)
    {
        end = start;
        if (start >= text.Length || text[start] != '{') return false;
        var depth = 0;
        for (; end < text.Length; end++)
        {
            if (text[end] == '\\') { end++; continue; }
            if (text[end] == '{') depth++;
            if (text[end] == '}' && --depth == 0) { end++; return true; }
        }
        return false;
    }

    public static bool IsBoxed(string text) =>
        text.StartsWith(@"\boxed{", StringComparison.Ordinal) && Group(text, 6, out var end) && end == text.Length;
}
