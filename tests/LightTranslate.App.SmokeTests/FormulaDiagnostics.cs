using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LightTranslate.App;
using LightTranslate.Core.Text;
using LightTranslate.Core.Documents;

internal static class FormulaDiagnostics
{
    internal static readonly string[] Cases =
    [
        @"\frac{TP}{TP+FN}", @"\dfrac{x}{y}", @"\tfrac12", @"\boldsymbol{\theta}\in\mathbb{R}^d",
        @"\begin{aligned}a&=b+c\\z&=\sqrt{x}\end{aligned}",
        @"\begin{align*}x&=y\\z&=1\end{align*}",
        @"\begin{gathered}x+y\\z-w\end{gathered}",
        @"\begin{cases}x^2 & x \ge 0\\-x & x < 0\end{cases}",
        @"\operatorname{softmax}\left(\frac{QK^\top}{\sqrt{d_k}}\right)V",
        @"\mathrm{softmax}(\mathbf{X})", @"\text{准确率}=\frac{TP+TN}{N}",
        @"\mathbb{E}_{x\sim\mathcal{D}}\left[\log p_\theta(y\mid x)\right]",
        @"\underset{\theta}{\arg\min}\,\mathcal{L}(\theta)", @"\argmax_x a_x",
        @"P(A\mid B)=\frac{P(B\mid A)P(A)}{P(B)}", @"\Vert x\Vert_2^2",
        @"\lVert\mathbf{x}-\mathbf{y}\rVert_2", @"\left\| A \right\|_F",
        @"\sum_{i=1}^n x_i^2\quad\text{where }x_i\in \mathbb R", @"\log \frac{e^{a}}{1+e^{a}}",
        @"\mathbf{W}\in\mathbb{R}^{d\times k}\tag{3}", @"\mathcal{L}_{\text{CE}}=-\sum_i y_i\log p_i",
        @"\hat{y}=\sigma(\mathbf{W}^{\mathsf{T}}\mathbf{x}+b)",
        @"\mathrm{AUROC}=0.91\;(95\%\,\mathrm{CI})", @"\boxed{F_1=\frac{2PR}{P+R}}",
        @"\begin{bmatrix}a&b\\c&d\end{bmatrix}", @"\partial_x f(x)\approx 2x", @"\displaystyle\sum_{i=0}^{n} i",
        @"f\colon\mathbb R\to \mathbb R", @"\operatorname*{arg\,max}_{x}P(x)", @"α + β ≤ γ × δ",
        @"\mathbb{1}[y\ne\hat y]", @"\mathcal{N}(\mu,\sigma^2)", @"90\%\pm1.2\%", @"\overline{x}\cdot\vec{y}",
        @"\mathscr{L}+\mathcal{L}", @"\mathbb{R}^{n\times d}", @"\begin{split}x&=a\\&+b\end{split}",
        @"\operatorname{Attention}(Q,K,V)=\operatorname{softmax}\!\left(\frac{QK^{\top}}{\sqrt{d_k}}\right)V"
    ];

    internal static void Run(Action<bool, string> check, Action pump)
    {
        var view = new MathTextView { Role = ReadingRole.Translation, ReadingScale = .96 };
        var scroll = new ScrollViewer
        {
            Content = view,
            Background = Brushes.White,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var win = new Window
        {
            Left = -21000,
            Top = -21000,
            Width = 540,
            Height = 850,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Content = scroll
        };
        try
        {
            win.Show();
            var markdown = MarkdownDocumentParser.Parse("```math\n\\frac{1}{2}\n```", "", 24);
            var row = new MarkdownFlowView.MarkdownFlowItem(markdown.Blocks.Single(), "");
            check(row.DisplayFormula == Visibility.Visible && row.RawVisibility == Visibility.Collapsed &&
                row.DisplayText == markdown.Blocks[0].Text, "版式翻译中的独立数学块可排版");
            var translated = new MarkdownFlowView.MarkdownFlowItem(markdown.Blocks[0] with
            {
                Kind = DocumentBlockKind.Body,
                Text = @"Let \(x\) be the score.",
                Translation = @"令 \(x\) 为评分。",
                Status = DocumentBlockStatus.Done
            }, "");
            check(translated.HasFormula && translated.SourceFormula == Visibility.Visible &&
                translated.FormulaVisibility == Visibility.Visible, "Markdown 译文和原文都支持非美元分隔符");
            view.Text = string.Join("\n", Cases.Select((x, i) => $"{i + 1:D2}　$" + x + "$"));
            pump();
            win.UpdateLayout();
            ReadingWorkspaceChecks.Capture(win, "formula-probe");
            check(view.RenderedFormulaCount == Cases.Length && view.FallbackFormulaCount == 0, "全部行内数学可见");
            scroll.ScrollToEnd();
            pump();
            ReadingWorkspaceChecks.Capture(win, "formula-probe-end");
            var extended = new[]
            {
                @"\underbrace{a+b+\cdots+c}_{n\text{ terms}}+\overbrace{x+y}^{2}",
                @"\stackrel{a}{\longrightarrow}\quad x \xrightarrow[]{f} y",
                @"\boxed{\frac{\alpha}{\beta}}+\gamma",
                @"\underset{\theta}{\arg\min}\,\mathcal{L}(\theta)\quad\overset{\mathrm{def}}{=}\quad x",
                @"\Vert A\Vert_F \quad \left\| A \right\|_F \quad \left| A \right|_F",
                @"\mathfrak{g}+\mathscr{L}+\mathcal{L}+\mathsf{T}+\mathbb{R}",
                @"\begin{bmatrix} a_{11} & \cdots & a_{1n} \\ \vdots & \ddots & \vdots \\ a_{m1} & \cdots & a_{mn}\end{bmatrix}",
                @"\text{交叉熵} = -\sum\limits_{i=1}^{n} y_i \log p_i",
                @"\left\{\begin{array}{ll}x,&x>0\\0,&x\le0\end{array}\right.",
                @"‖x‖₂ ≤ ε,\quad ℝ^{d×k},\quad Δx = x₁ − x₀"
            };
            view.Text = string.Join("\n", extended.Select(x => "$$" + x + "$$"));
            scroll.ScrollToHome();
            pump();
            ReadingWorkspaceChecks.Capture(win, "formula-extended");
            check(view.RenderedFormulaCount == extended.Length, "扩展数学排版");
            string[] notation =
            [
                @"\hat{\mu}\xrightarrow[n\to\infty]{p}\mu\quad z\xleftarrow{\text{编码}}x",
                @"\overrightarrow{AB}+\overrightarrow{BC}=\overrightarrow{AC}\quad\overleftrightarrow{xy}",
                @"\begin{alignedat}{2}a&=b & c&=d\\e&=f & g&=h\end{alignedat}",
                @"x\notin U,\quad U\subsetneq V,\quad A\nsubseteq B,\quad\llbracket z>0\rrbracket",
                @"\text{样本 }x ∉ I,\quad I\longmapsto f(I)",
                @"\text{输入 } X \xrightarrow[\theta_0]{\text{线性投影}} Y \xrightarrow{\text{归一化}} Z",
                @"\begin{multline*}a+b+c+d\\=e+f\end{multline*}",
                @"\hat y=\mathop{\mathrm{argmax}}\limits_{k\in\{1,\dots,K\}}z_k",
                @"\begin{dcases}t & t>0\\0 & t\le 0\end{dcases}",
                @"\mathrm{KL}(p\mathbin\Vert q)\ge 0\quad \textrm{Log-likelihood}=\sum_i\log p(x_i)",
                @"x\lt y,\quad p\lt 0.05,\quad z\gt 0"
            ];
            view.Text = string.Join("\n", notation.Select(x => "$$" + x + "$$"));
            scroll.ScrollToHome();
            pump();
            ReadingWorkspaceChecks.Capture(win, "formula-notation");
            check(view.RenderedFormulaCount == notation.Length && view.FallbackFormulaCount == 0, "多行推导、负关系和上下标签箭头");
            view.SelectAll();
            check(view.SelectedSource == view.Text, "复制新记号时保留上下标和来源语法");
            foreach (var latex in notation)
                check(NotebookFormula.Render(new(MathTextKind.DisplayMath, latex, "$$" + latex + "$$"),
                    view.Dispatcher, default)?.Length > 100, "文档中的推导与箭头可见");
            view.Text = @"$\choose{n}{k}$ 和 $a\coloneq b$";
            check(view.FallbackFormulaCount == 2, "无效或有歧义的语法保留源码");
            double Width(string latex)
            {
                var sample = new MathFontFormulaView(LightTranslate.Core.Translation.LatexRenderPolicy.Prepare(latex), 20);
                sample.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                return sample.DesiredSize.Width;
            }
            check(Math.Abs(Width(@"\left\| A \right\|_F") - Width(@"\Vert A \Vert_F")) < .1 &&
                Width(@"\left\| A \right\|_F") > Width(@"\left| A \right|_F") + 3,
                "范数不能误画成绝对值");
            check(new MathFontFormulaView(@"\mathfrak{g}\mathscr{L}\mathsf{T}\mathbb{R}", 20)
                is { StyledGlyphCount: 4, BlackboardGlyphCount: 1 }, "四种字母表使用不同字形");
            foreach (var x in extended)
            {
                var part = new MathTextPart(MathTextKind.DisplayMath, x, "$$" + x + "$$");
                check(NotebookFormula.Render(part, view.Dispatcher, default)?.Length > 100, "扩展公式可导出");
            }
            for (var i = 0; i < Cases.Length; i++)
            {
                var text = "$$" + Cases[i] + "$$";
                var probe = new MathTextView { Text = text };
                var png = NotebookFormula.Render(MathTextParser.Parse(text).Single(), probe.Dispatcher, default);
                check(probe.RenderedFormulaCount == 1 && png?.Length > 100, $"公式 {i + 1} 屏幕和导出都应可见");
            }
            const string content = "前文 α $x_i$，考察召回率。\r\n\r\n" +
                @"\[\mathrm{Recall}=\frac{TP}{TP+FN}\]" + "\r\n" + @"末尾 $\unknownMacro{z}$。";
            view.Text = content;
            view.Highlight = "召回";
            pump();
            check(view.RenderedFormulaCount == 2 && view.FallbackFormulaCount == 1, "不支持的公式保留原文");
            view.SelectAll();
            check(view.SelectedSource == content, "全选保留源公式及 CRLF");
            var first = (System.Windows.Documents.Paragraph)view.Document.Blocks.FirstBlock!;
            var last = (System.Windows.Documents.Paragraph)view.Document.Blocks.LastBlock!;
            var firstRun = (System.Windows.Documents.Run)first.Inlines.FirstInline!;
            var lastRun = (System.Windows.Documents.Run)last.Inlines.LastInline!;
            view.Selection.Select(firstRun.ContentStart.GetPositionAtOffset(1), lastRun.ContentStart);
            check(view.SelectedSource == content[1..^1], "跨段落与高亮词的选择保留源代码 " + view.SelectedSource);
            var inline = first.Inlines.OfType<System.Windows.Documents.InlineUIContainer>().Single();
            view.Selection.Select(inline.ContentStart, inline.ContentEnd);
            check(view.SelectedSource == "$x_i$", "单独选中行内公式不带邻字");
            string? copied = null;
            view.SelectionCopyRequested += text => copied = text;
            System.Windows.Input.ApplicationCommands.Copy.Execute(null, view);
            check(copied == "$x_i$", "路由复制选区时保留公式");
            var display = view.Document.Blocks.OfType<System.Windows.Documents.BlockUIContainer>().Single();
            view.Selection.Select(display.ContentStart, display.ContentEnd);
            check(view.SelectedSource == @"\[\mathrm{Recall}=\frac{TP}{TP+FN}\]", "独立公式保留原分隔符");
            view.Selection.Select(firstRun.ContentStart, firstRun.ContentStart.GetPositionAtOffset(2));
            check(view.SelectedSource == "前文", "未选中数学时按原字复制");
            win.Width = 215;
            view.Text = "窄栏中注意力的计算为\n$$" + Cases[^1] + "$$\n保留最后的值向量。";
            pump();
            var block = (Border)view.FormulaElements.Single();
            check(block.Child is ScrollViewer { ScrollableWidth: > 0 } && block.ActualWidth <= view.ActualWidth,
                "长式在窄栏能横移到最后一项");
            win.Width = 840;
            pump();
            check(((Border)view.FormulaElements.Single()).Child is ScrollViewer { ScrollableWidth: < 1 },
                "拉宽后恢复完整公式");
        }
        finally { win.Close(); }
    }
}
