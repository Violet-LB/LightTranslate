using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WpfMath.Parsers;
using WpfMath.Rendering;
using Brush = System.Windows.Media.Brush;
using Control = System.Windows.Controls.Control;
using Pen = System.Windows.Media.Pen;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;

namespace LightTranslate.App;

// WpfMath 2.1 缺少数学粗体、黑板字体，且 text 只接受单个 UTF-16 字符。
// 在本地绘图中补齐字形；保留解析器的上下标布局，复制内容仍为原始 LaTeX。
internal sealed class MathFontFormulaView : Control
{
    private static readonly Regex FontCommand = new(
        @"\\(boldsymbol|mathbf|bm|mathbb)\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Color Marker = Color.FromArgb(1, 1, 2, 3);
    private static readonly Lazy<GlyphTypeface> BlackboardTypeface = new(() =>
        new Typeface("Cambria Math").TryGetGlyphTypeface(out var font) ? font :
            throw new InvalidOperationException("未找到数学字体"));
    private readonly string _formula;
    private readonly double _scale;
    private readonly DrawingGroup _drawing;
    private readonly Rect _bounds;
    private readonly SolidColorBrush _ink = new();
    public int BoldGlyphCount { get; private set; }
    public int BlackboardGlyphCount { get; private set; }

    public static bool IsRequired(string latex) => FontCommand.IsMatch(latex);

    public MathFontFormulaView(string latex, double scale)
    {
        _formula = Prepare(latex);
        _scale = scale;
        var parsed = WpfTeXFormulaParser.Instance.Parse(_formula);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            parsed.RenderTo(context, WpfTeXEnvironment.Create(scale: scale,
                systemTextFontName: MathTextView.SystemFontFor(_formula)), scale);
        }
        _drawing = visual.Drawing.Clone();
        PrepareDrawing(_drawing);
        _bounds = _drawing.Bounds;
        SetResourceReference(ForegroundProperty, "TextBrush");
    }

    protected override Size MeasureOverride(Size constraint) =>
        new(_bounds.Width + 4, _bounds.Height + 4);

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        _ink.Color = Foreground is SolidColorBrush brush ? brush.Color : Colors.Black;
        context.PushTransform(new TranslateTransform(2 - _bounds.X, 2 - _bounds.Y));
        context.DrawDrawing(_drawing);
        context.Pop();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty) InvalidateVisual();
    }

    private void PrepareDrawing(DrawingGroup group)
    {
        for (var index = 0; index < group.Children.Count; index++)
        {
            switch (group.Children[index])
            {
                case DrawingGroup child:
                    PrepareDrawing(child);
                    break;
                case GlyphRunDrawing glyph:
                    if (BlackboardCharacter(glyph.ForegroundBrush) is { } letter)
                    {
                        group.Children[index] = CreateBlackboardDrawing(glyph.GlyphRun, letter);
                        BlackboardGlyphCount++;
                    }
                    else if (IsMarker(glyph.ForegroundBrush))
                    {
                        group.Children[index] = new GeometryDrawing(_ink,
                            new Pen(_ink, _scale * 0.022), glyph.GlyphRun.BuildGeometry());
                        BoldGlyphCount++;
                    }
                    else if (IsDefaultInk(glyph.ForegroundBrush)) glyph.ForegroundBrush = _ink;
                    break;
                case GeometryDrawing geometry:
                    if (geometry.Brush is not null &&
                        (IsDefaultInk(geometry.Brush) || IsMarker(geometry.Brush))) geometry.Brush = _ink;
                    if (geometry.Pen is not null &&
                        (IsDefaultInk(geometry.Pen.Brush) || IsMarker(geometry.Pen.Brush))) geometry.Pen.Brush = _ink;
                    break;
            }
        }
    }

    private static bool IsMarker(Brush? brush) =>
        brush is SolidColorBrush solid && solid.Color == Marker;
    private static bool IsDefaultInk(Brush? brush) =>
        brush is null || brush is SolidColorBrush solid && solid.Color == Colors.Black;

    private static char? BlackboardCharacter(Brush? brush) =>
        brush is SolidColorBrush { Color: { A: 1, R: 2, G: 3 } color } &&
        char.IsAsciiLetterOrDigit((char)color.B) ? (char)color.B : null;

    private GeometryDrawing CreateBlackboardDrawing(GlyphRun placeholder, char letter)
    {
        var codepoint = letter switch
        {
            'C' => 0x2102, 'H' => 0x210D, 'N' => 0x2115, 'P' => 0x2119,
            'Q' => 0x211A, 'R' => 0x211D, 'Z' => 0x2124,
            >= 'A' and <= 'Z' => 0x1D538 + letter - 'A',
            >= 'a' and <= 'z' => 0x1D552 + letter - 'a',
            _ => 0x1D7D8 + letter - '0'
        };
        var typeface = BlackboardTypeface.Value;
        if (!typeface.CharacterToGlyphMap.TryGetValue(codepoint, out var glyphIndex))
            throw new FormatException("数学字体不支持此黑板字符");
        var advance = typeface.AdvanceWidths[glyphIndex] * placeholder.FontRenderingEmSize;
        var run = new GlyphRun(typeface, 0, false, placeholder.FontRenderingEmSize,
            placeholder.PixelsPerDip, [glyphIndex], placeholder.BaselineOrigin, [advance],
            null, null, null, null, null, null);
        var geometry = run.BuildGeometry();
        // 匹配解析器已为此原子分配的字宽，不挤占后续符号和上下标的位置。
        var reservedWidth = placeholder.GlyphTypeface.AdvanceWidths[placeholder.GlyphIndices[0]] *
            placeholder.FontRenderingEmSize;
        geometry.Transform = new ScaleTransform(reservedWidth / advance, 1,
            placeholder.BaselineOrigin.X, placeholder.BaselineOrigin.Y);
        return new GeometryDrawing(_ink, null, geometry);
    }

    private static string Prepare(string latex)
    {
        var output = new StringBuilder();
        var position = 0;
        while (FontCommand.Match(latex, position) is { Success: true } match)
        {
            output.Append(latex, position, match.Index - position);
            var start = match.Index + match.Length;
            while (start < latex.Length && char.IsWhiteSpace(latex[start])) start++;
            if (start >= latex.Length) throw new FormatException("数学字体命令缺少内容");
            var end = start;
            string argument;
            if (latex[start] == '{')
            {
                var depth = 1;
                while (++end < latex.Length && depth > 0)
                {
                    if (latex[end] == '{') depth++;
                    if (latex[end] == '}') depth--;
                }
                if (depth != 0) throw new FormatException("数学字体命令缺少闭合括号");
                // 循环退出时 end 已在闭合括号之后。
                argument = latex[(start + 1)..(end - 1)];
            }
            else
            {
                end++;
                if (latex[start] == '\\')
                    while (end < latex.Length && char.IsAsciiLetter(latex[end])) end++;
                argument = latex[start..end];
            }
            if (match.Groups[1].Value == "mathbb")
            {
                output.Append('{');
                foreach (var character in argument)
                {
                    if (char.IsWhiteSpace(character)) continue;
                    if (!char.IsAsciiLetterOrDigit(character))
                        throw new FormatException("黑板字体内容必须是拉丁字母或数字");
                    output.Append(@"\color[ARGB]{1,2,3,").Append((int)character)
                        .Append(@"}{\text{").Append(character).Append("}}");
                }
                output.Append('}');
            }
            else
            {
                var body = Prepare(argument);
                if (match.Groups[1].Value == "mathbf") body = @"\mathrm{" + body + "}";
                output.Append(@"\color[ARGB]{1,1,2,3}{").Append(body).Append('}');
            }
            position = end;
        }
        return output.Append(latex, position, latex.Length - position).ToString();
    }
}
