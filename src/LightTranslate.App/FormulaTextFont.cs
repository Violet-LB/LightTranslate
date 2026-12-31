using System.Windows.Media;
using XamlMath;
using XamlMath.Fonts;
using XamlMath.Utils;

namespace LightTranslate.App;

// WpfMath 的 \text 一次只选一种系统字体。让每个字符使用对应字形的原生度量，
// 这样在同一句中文里写 ∉、⟶ 或矩阵省略号时，文字与数学符号都能正常排版。
internal sealed class FormulaTextFont(ITeXFont prose, ITeXFont symbols, GlyphTypeface mathFace) : ITeXFont
{
    private ITeXFont For(char value) => value is >= '\u2100' and <= '\u2aff' &&
        mathFace.CharacterToGlyphMap.ContainsKey(value) ? symbols : prose;

    public Result<CharInfo> GetCharInfo(char character, string textStyle, TexStyle style) =>
        For(character).GetCharInfo(character, textStyle, style);
    public Result<CharInfo> GetDefaultCharInfo(char character, TexStyle style) =>
        For(character).GetDefaultCharInfo(character, style);

    // 其余字体行为由排版库决定。此适配器仅用于 TextFont，不接管 MathFont 的公式度量。
    public double Size => prose.Size;
    public bool SupportsMetrics => prose.SupportsMetrics;
    public CharFont? GetLigature(CharFont left, CharFont right) => prose.GetLigature(left, right);
    public double GetKern(CharFont left, CharFont right, TexStyle style) => prose.GetKern(left, right, style);
    public double GetSkew(CharFont font, TexStyle style) => prose.GetSkew(font, style);
    public double GetQuad(int id, TexStyle style) => prose.GetQuad(id, style);
    public double GetXHeight(TexStyle style, int id) => prose.GetXHeight(style, id);
    public Result<CharInfo> GetCharInfo(CharFont font, TexStyle style) => prose.GetCharInfo(font, style);
    public Result<CharInfo> GetCharInfo(string name, TexStyle style) => prose.GetCharInfo(name, style);
    public ExtensionChar GetExtension(CharInfo info, TexStyle style) => prose.GetExtension(info, style);
    public bool IsExtensionChar(CharInfo info) => prose.IsExtensionChar(info);
    public CharInfo GetNextLargerCharInfo(CharInfo info, TexStyle style) => prose.GetNextLargerCharInfo(info, style);
    public bool HasNextLarger(CharInfo info) => prose.HasNextLarger(info);
    public bool HasSpace(int id) => prose.HasSpace(id);
    public int GetMuFontId() => prose.GetMuFontId();
    public double GetAxisHeight(TexStyle style) => prose.GetAxisHeight(style);
    public double GetBigOpSpacing1(TexStyle style) => prose.GetBigOpSpacing1(style);
    public double GetBigOpSpacing2(TexStyle style) => prose.GetBigOpSpacing2(style);
    public double GetBigOpSpacing3(TexStyle style) => prose.GetBigOpSpacing3(style);
    public double GetBigOpSpacing4(TexStyle style) => prose.GetBigOpSpacing4(style);
    public double GetBigOpSpacing5(TexStyle style) => prose.GetBigOpSpacing5(style);
    public double GetSub1(TexStyle style) => prose.GetSub1(style);
    public double GetSub2(TexStyle style) => prose.GetSub2(style);
    public double GetSubDrop(TexStyle style) => prose.GetSubDrop(style);
    public double GetSup1(TexStyle style) => prose.GetSup1(style);
    public double GetSup2(TexStyle style) => prose.GetSup2(style);
    public double GetSup3(TexStyle style) => prose.GetSup3(style);
    public double GetSupDrop(TexStyle style) => prose.GetSupDrop(style);
    public double GetNum1(TexStyle style) => prose.GetNum1(style);
    public double GetNum2(TexStyle style) => prose.GetNum2(style);
    public double GetNum3(TexStyle style) => prose.GetNum3(style);
    public double GetDenom1(TexStyle style) => prose.GetDenom1(style);
    public double GetDenom2(TexStyle style) => prose.GetDenom2(style);
    public double GetDefaultLineThickness(TexStyle style) => prose.GetDefaultLineThickness(style);
    public double GetSpace(TexStyle style) => prose.GetSpace(style);
}
