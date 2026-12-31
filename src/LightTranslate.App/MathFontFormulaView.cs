using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using LightTranslate.Core.Translation;
using WpfMath.Parsers;
using WpfMath.Rendering;
using XamlMath;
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
    // WpfMath 2.1 每次 Create 都会重新打开内嵌字体。WPF 的资源包在应用存续期间持有
    // 这些流。仅按字号和字体复用字体表，每次排版使用独立的 LastFontId 和独立画刷。
    [ThreadStatic]
    private static Dictionary<(double Scale, string Family), TexEnvironment>? _fonts;

    private static TexEnvironment EnvironmentFor(double scale, string family)
    {
        var fonts = _fonts ??= [];
        if (!fonts.TryGetValue((scale, family), out var template))
        {
            template = WpfTeXEnvironment.Create(scale: scale, systemTextFontName: family);
            if (family == "Cambria Math")
            {
                var prose = EnvironmentFor(scale, "Microsoft YaHei UI").TextFont;
                template = template with { TextFont = new FormulaTextFont(prose, template.TextFont, MathTypeface.Value) };
            }
            if (fonts.Count >= 48) fonts.Remove(fonts.Keys.First());
            fonts.Add((scale, family), template);
        }
        return template with { };
    }

    private static readonly Regex FontCommand = new(
        @"\\(boldsymbol|mathbf|bm|mathbb|mathscr|mathfrak|mathsf)\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex Decorations = new(
        @"\\(?:(boxed|underbrace|overbrace|underset|overset|overrightarrow|overleftarrow|overleftrightarrow)|(x(?:left|right)arrow)\s*(?:\[([^\[\]]*)\])?)\s*\{",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Color Marker = Color.FromArgb(1, 1, 2, 3);
    private static readonly Lazy<GlyphTypeface> MathTypeface = new(() =>
        new Typeface("Cambria Math").TryGetGlyphTypeface(out var font) ? font :
            throw new InvalidOperationException("未找到数学字体"));
    private readonly string _formula;
    private readonly double _scale;
    private readonly DrawingGroup _drawing;
    private readonly Rect _bounds;
    private readonly SolidColorBrush _ink;
    private enum Decoration : byte { Box = 1, Underbrace, Overbrace, Below, Above, Right, Left, Both, LabelRight, LabelLeft }
    private sealed record Annotation(Decoration Kind, MathFontFormulaView? Top, MathFontFormulaView? Bottom);
    private readonly List<Annotation> _annotations = [];
    public int BoldGlyphCount { get; private set; }
    public int BlackboardGlyphCount { get; private set; }
    public int StyledGlyphCount { get; private set; }

    public MathFontFormulaView(string latex, double scale) : this(latex, scale, new SolidColorBrush()) { }

    private MathFontFormulaView(string latex, double scale, SolidColorBrush ink)
    {
        _ink = ink;
        var boxed = LatexRenderPolicy.IsBoxed(latex);
        _scale = scale;
        _formula = Prepare(Decorate(boxed ? latex[7..^1] : latex));
        var parsed = WpfTeXFormulaParser.Instance.Parse(_formula);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            parsed.RenderTo(context, EnvironmentFor(scale, MathTextView.SystemFontFor(_formula)), scale);
        }
        _drawing = visual.Drawing.Clone();
        PrepareDrawing(_drawing);
        if (boxed && !_drawing.Bounds.IsEmpty)
        {
            var rect = _drawing.Bounds;
            rect.Inflate(scale * .3, scale * .24);
            _drawing.Children.Add(new GeometryDrawing(null, new Pen(_ink, scale * .055), new RectangleGeometry(rect)));
        }
        _bounds = _drawing.Bounds;
        if (_bounds.IsEmpty) throw new FormatException("公式没有可见内容。");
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
                    if (FontCharacter(glyph.ForegroundBrush) is { } styled)
                    {
                        group.Children[index] = CreateStyledDrawing(glyph.GlyphRun, styled.Letter, styled.Alphabet);
                        if (styled.Alphabet == 3) BlackboardGlyphCount++;
                        StyledGlyphCount++;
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
                    if (geometry.Brush is SolidColorBrush { Color: { A: 1, R: 8 } color } &&
                        color.B < _annotations.Count && (byte)_annotations[color.B].Kind == color.G &&
                        geometry.Geometry is RectangleGeometry rectangle)
                    {
                        group.Children[index] = DrawAnnotation(rectangle.Rect, _annotations[color.B]);
                        break;
                    }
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

    // 让 XamlMath 度量子式的实际宽高。仅在自己的 DrawingGroup 上把背景标志替换为细框或大括号。
    private GeometryDrawing DrawDecoration(Rect bounds, Decoration kind)
    {
        var pen = new Pen(_ink, _scale * .05);
        if (kind == Decoration.Box)
        {
            bounds.Inflate(_scale * .12, _scale * .14);
            return new GeometryDrawing(null, pen, new RectangleGeometry(bounds));
        }
        if (kind is Decoration.Right or Decoration.Left or Decoration.Both or Decoration.LabelRight or Decoration.LabelLeft)
        {
            var arrow = new StreamGeometry();
            var center = kind is Decoration.LabelRight or Decoration.LabelLeft
                ? bounds.Top + bounds.Height * .5 : bounds.Top - _scale * .24;
            var head = Math.Min(bounds.Width * .33, _scale * .3);
            using (var context = arrow.Open())
            {
                context.BeginFigure(new(bounds.Left, center), false, false);
                context.LineTo(new(bounds.Right, center), true, false);
                void Tip(double end, double inner)
                {
                    context.BeginFigure(new(inner, center - head * .5), false, false);
                    context.LineTo(new(end, center), true, false);
                    context.LineTo(new(inner, center + head * .5), true, false);
                }
                if (kind is not (Decoration.Left or Decoration.LabelLeft)) Tip(bounds.Right, bounds.Right - head);
                if (kind is not (Decoration.Right or Decoration.LabelRight)) Tip(bounds.Left, bounds.Left + head);
            }
            return new GeometryDrawing(null, pen, arrow);
        }
        var y = kind == Decoration.Underbrace ? bounds.Bottom + _scale * .08 : bounds.Top - _scale * .08;
        var a = Math.Min(bounds.Width / 6, _scale * .16);
        var b = kind == Decoration.Underbrace ? a : -a;
        var x = bounds.Left;
        var mid = x + bounds.Width / 2;
        var line = new StreamGeometry();
        using (var context = line.Open())
        {
            context.BeginFigure(new(x, y), false, false);
            context.QuadraticBezierTo(new(x, y + b), new(x + a, y + b), true, true);
            context.LineTo(new(mid - a, y + b), true, true);
            context.QuadraticBezierTo(new(mid, y + b), new(mid, y + 2 * b), true, true);
            context.QuadraticBezierTo(new(mid, y + b), new(mid + a, y + b), true, true);
            context.LineTo(new(bounds.Right - a, y + b), true, true);
            context.QuadraticBezierTo(new(bounds.Right, y + b), new(bounds.Right, y), true, true);
        }
        return new GeometryDrawing(null, pen, line);
    }

    private DrawingGroup DrawAnnotation(Rect basis, Annotation annotation)
    {
        var group = new DrawingGroup();
        if (annotation.Kind is Decoration.LabelRight or Decoration.LabelLeft)
        {
            var span = Math.Max(annotation.Top?._bounds.Width ?? 0, annotation.Bottom?._bounds.Width ?? 0);
            var length = Math.Clamp(span + .24 * _scale, 1.2 * _scale, 16 * _scale);
            basis.Inflate(Math.Max(0, length - basis.Width) * .5, 0);
        }
        if (annotation.Kind is not (Decoration.Above or Decoration.Below))
            group.Children.Add(DrawDecoration(basis, annotation.Kind));
        var gap = (annotation.Kind is Decoration.Underbrace or Decoration.Overbrace ? .52 : .14) * _scale;
        void Place(MathFontFormulaView? script, bool below)
        {
            if (script == null) return;
            var y = below ? basis.Bottom + gap : basis.Top - gap - script._bounds.Height;
            var x = basis.Left + (basis.Width - script._bounds.Width) / 2;
            var placed = new DrawingGroup
            {
                Transform = new TranslateTransform(x - script._bounds.Left, y - script._bounds.Top)
            };
            placed.Children.Add(script._drawing);
            group.Children.Add(placed);
        }
        Place(annotation.Top, false);
        Place(annotation.Bottom, true);
        return group;
    }

    private string Decorate(string latex)
    {
        if (!Decorations.IsMatch(latex)) return latex;
        static int EndOfGroup(string text, int start)
        {
            var depth = 0;
            for (var p = start; p < text.Length; p++)
            {
                if (text[p] == '\\') { p++; continue; }
                if (text[p] == '{') depth++;
                if (text[p] == '}' && --depth == 0) return p + 1;
            }
            throw new FormatException("公式标注缺少闭合括号");
        }
        var output = new StringBuilder();
        var at = 0;
        while (Decorations.Match(latex, at) is { Success: true } match)
        {
            output.Append(latex, at, match.Index - at);
            var first = match.Index + match.Length - 1;
            var end = EndOfGroup(latex, first);
            var kind = match.Groups[1].Value switch
            {
                "boxed" => Decoration.Box,
                "underbrace" => Decoration.Underbrace,
                "overbrace" => Decoration.Overbrace,
                "underset" => Decoration.Below,
                "overset" => Decoration.Above,
                "overrightarrow" => Decoration.Right,
                "overleftarrow" => Decoration.Left,
                "overleftrightarrow" => Decoration.Both,
                _ => match.Groups[2].Value == "xrightarrow" ? Decoration.LabelRight : Decoration.LabelLeft
            };
            var basis = latex[first..end];
            var label = "";
            at = end;
            while (at < latex.Length && char.IsWhiteSpace(latex[at])) at++;
            if (kind is Decoration.LabelRight or Decoration.LabelLeft)
            {
                label = basis[1..^1];
                // 沿用排版器的数学轴，画一条与上、下标签同宽的矢量箭头。
                basis = @"{\color[ARGB]{0,0,0,0}{\rightarrow}}";
            }
            else if (kind is Decoration.Below or Decoration.Above)
            {
                if (at >= latex.Length || latex[at] != '{') throw new FormatException("标注缺少底项");
                label = basis[1..^1];
                end = EndOfGroup(latex, at);
                basis = latex[at..end];
                at = end;
            }
            else if (kind is Decoration.Underbrace or Decoration.Overbrace && at + 1 < latex.Length &&
                latex[at] == (kind == Decoration.Underbrace ? '_' : '^') &&
                latex[at + 1] == '{')
            {
                var labelEnd = EndOfGroup(latex, at + 1);
                label = latex[(at + 2)..(labelEnd - 1)];
                at = labelEnd;
            }
            if (_annotations.Count >= 256) throw new FormatException("过多的公式标注");
            var isBelow = kind is Decoration.Underbrace or Decoration.Below;
            MathFontFormulaView? Script(string text) =>
                string.IsNullOrWhiteSpace(text) ? null : new MathFontFormulaView(text, _scale * .7, _ink);
            var top = isBelow ? null : Script(label);
            var bottom = Script(isBelow ? label : match.Groups[3].Value);
            var padding = @"\,";
            if (kind is Decoration.LabelRight or Decoration.LabelLeft)
            {
                var span = Math.Max(top?._bounds.Width ?? 0, bottom?._bounds.Width ?? 0);
                if (span > 15.75 * _scale) throw new FormatException("箭头标注过长");
                padding = string.Concat(Enumerable.Repeat(@"\,", (int)Math.Clamp(Math.Ceiling(3 * (span / _scale - .45)), 2, 48)));
            }
            output.Append(padding).Append(@"\colorbox[ARGB]{1,8,").Append((byte)kind).Append(',').Append(_annotations.Count)
                .Append('}').Append(basis).Append(padding);
            _annotations.Add(new Annotation(kind, top, bottom));
        }
        return output.Append(latex, at, latex.Length - at).ToString();
    }
    private static bool IsDefaultInk(Brush? brush) =>
        brush is null || brush is SolidColorBrush solid && solid.Color == Colors.Black;

    private static (char Letter, byte Alphabet)? FontCharacter(Brush? brush) =>
        brush is SolidColorBrush { Color: { A: 1, R: 2, G: >= 3 and <= 6 } color } &&
        char.IsAsciiLetterOrDigit((char)color.B) ? ((char)color.B, color.G) : null;

    private static int MathCodepoint(char letter, byte alphabet)
    {
        if (alphabet == 4) return letter switch
        {
            'B' => 0x212C,
            'E' => 0x2130,
            'F' => 0x2131,
            'H' => 0x210B,
            'I' => 0x2110,
            'L' => 0x2112,
            'M' => 0x2133,
            'R' => 0x211B,
            'e' => 0x212F,
            'g' => 0x210A,
            'o' => 0x2134,
            >= 'A' and <= 'Z' => 0x1D49C + letter - 'A',
            >= 'a' and <= 'z' => 0x1D4B6 + letter - 'a',
            _ => letter
        };
        if (alphabet == 5) return letter switch
        {
            'C' => 0x212D,
            'H' => 0x210C,
            'I' => 0x2111,
            'R' => 0x211C,
            'Z' => 0x2128,
            >= 'A' and <= 'Z' => 0x1D504 + letter - 'A',
            >= 'a' and <= 'z' => 0x1D51E + letter - 'a',
            _ => letter
        };
        if (alphabet == 6) return letter switch
        {
            >= 'A' and <= 'Z' => 0x1D5A0 + letter - 'A',
            >= 'a' and <= 'z' => 0x1D5BA + letter - 'a',
            _ => 0x1D7E2 + letter - '0'
        };
        return letter switch
        {
            'C' => 0x2102, 'H' => 0x210D, 'N' => 0x2115, 'P' => 0x2119,
            'Q' => 0x211A, 'R' => 0x211D, 'Z' => 0x2124,
            >= 'A' and <= 'Z' => 0x1D538 + letter - 'A',
            >= 'a' and <= 'z' => 0x1D552 + letter - 'a',
            _ => 0x1D7D8 + letter - '0'
        };
    }

    private GeometryDrawing CreateStyledDrawing(GlyphRun placeholder, char letter, byte alphabet)
    {
        var codepoint = MathCodepoint(letter, alphabet);
        var typeface = MathTypeface.Value;
        if (!typeface.CharacterToGlyphMap.TryGetValue(codepoint, out var glyphIndex))
            throw new FormatException("数学字体不支持此字符");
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
            var alphabet = match.Groups[1].Value switch
            {
                "mathbb" => 3,
                "mathscr" => 4,
                "mathfrak" => 5,
                "mathsf" => 6,
                _ => 0
            };
            if (alphabet != 0)
            {
                output.Append('{');
                foreach (var character in argument)
                {
                    if (char.IsWhiteSpace(character)) continue;
                    if (!char.IsAsciiLetterOrDigit(character))
                        throw new FormatException("此数学字体需要拉丁字母或数字");
                    output.Append(@"\color[ARGB]{1,2,").Append(alphabet).Append(',').Append((int)character)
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
