using LightTranslate.Core.Geometry;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.Advanced;
using PdfSharpCore.Pdf.Content;
using PdfSharpCore.Pdf.Content.Objects;
using PdfSharpCore.Pdf.IO;

namespace LightTranslate.Infrastructure.Documents.Pdf;

/// <summary>
/// 从 PDF 内容流里删除"被翻译块"覆盖的文字（真正去掉原文，而不是白底遮盖）。
///
/// 做法：用 PdfSharpCore 打开 PDF（MIT 许可，仅用于修改内容流），把页面内容与
/// Form XObject 里的文字算子解析出来，跟踪 CTM/文本矩阵，只删除起点落在翻译块
/// 遮盖矩形内的 Tj/TJ/'/" 算子；图片、矢量线条、背景与其它文字的字节原样保留。
/// 删除后的 PDF 交给 PdfPig 写出器复制页并叠加中文，这样译文页既没有原文文字，
/// 也不会用白底吃掉水印/底纹。
/// </summary>
internal static class PdfTextRedactor
{
    /// <summary>尝试删除一页上给定矩形内的文字。失败时返回 false（调用方退回白底遮盖）。</summary>
    public static bool TryRedact(
        string sourcePath,
        IReadOnlyList<IReadOnlyList<ScreenRect>> masksByPage,
        out byte[] bytes,
        out int removedOperators,
        out string message)
    {
        bytes = [];
        removedOperators = 0;
        message = string.Empty;
        try
        {
            using var document = PdfReader.Open(sourcePath, PdfDocumentOpenMode.Modify);
            if (document.PageCount != masksByPage.Count)
            {
                message = "页数与布局记录不一致，未删除原文。";
                return false;
            }

            for (var index = 0; index < document.PageCount; index++)
            {
                var page = document.Pages[index];
                var masks = masksByPage[index];
                if (masks.Count == 0)
                {
                    continue;
                }

                if (page.Rotate % 360 != 0 ||
                    page.MediaBox.X1 != 0 ||
                    page.MediaBox.Y1 != 0)
                {
                    message = "页面有旋转或非零 MediaBox 原点，未删除原文。";
                    return false;
                }

                var visited = new HashSet<PdfDictionary>();
                var pageHeight = page.Height.Point;
                var pageSequence = ContentReader.ReadContent(page);
                Walk(
                    pageSequence,
                    page.Resources,
                    XMatrix.Identity,
                    masks,
                    pageHeight,
                    0,
                    visited,
                    ref removedOperators);
                page.Contents.ReplaceContent(pageSequence);
            }

            using var output = new MemoryStream();
            document.Save(output, false);
            bytes = output.ToArray();
            return bytes.Length > 0;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            message = "内容流重写失败：" + exception.Message;
            bytes = [];
            removedOperators = 0;
            return false;
        }
    }

    private static void Walk(
        CSequence sequence,
        PdfDictionary? resources,
        XMatrix ctm,
        IReadOnlyList<ScreenRect> masks,
        double pageHeight,
        int depth,
        HashSet<PdfDictionary> visited,
        ref int removed)
    {
        var ctmStack = new Stack<XMatrix>();
        var tm = XMatrix.Identity;
        var tlm = XMatrix.Identity;
        var leading = 0.0;
        var removeAt = new List<int>();
        for (var index = 0; index < sequence.Count; index++)
        {
            if (sequence[index] is not COperator op)
            {
                continue;
            }

            switch (op.Name)
            {
                case "q":
                    ctmStack.Push(ctm);
                    break;
                case "Q":
                    if (ctmStack.Count > 0)
                    {
                        ctm = ctmStack.Pop();
                    }
                    break;
                case "cm":
                    ctm = Multiply(ToMatrix(op.Operands), ctm);
                    break;
                case "BT":
                    tm = XMatrix.Identity;
                    tlm = XMatrix.Identity;
                    break;
                case "Tm":
                    tm = tlm = ToMatrix(op.Operands);
                    break;
                case "Td":
                case "TD":
                    var tx = Number(op.Operands, 0);
                    var ty = Number(op.Operands, 1);
                    if (op.Name == "TD")
                    {
                        leading = -ty;
                    }

                    tlm = Multiply(Translate(tx, ty), tlm);
                    tm = tlm;
                    break;
                case "T*":
                    tlm = Multiply(Translate(0, -leading), tlm);
                    tm = tlm;
                    break;
                case "TL":
                    leading = Number(op.Operands, 0);
                    break;
                case "Do":
                    if (depth < 4 &&
                        resources is not null &&
                        op.Operands.Count > 0 &&
                        op.Operands[0] is CName name)
                    {
                        var form = ResolveForm(resources, name.Name);
                        if (form is not null && visited.Add(form))
                        {
                            var matrix = form.Elements.ContainsKey("/Matrix")
                                ? form.Elements.GetMatrix("/Matrix")
                                : XMatrix.Identity;
                            var combined = Multiply(matrix, ctm);
                            var combinedForForm = combined;
                            var formResources = form.Elements.GetDictionary("/Resources")
                                ?? resources;
                            var formContent = form.Stream?.UnfilteredValue
                                ?? form.Stream?.Value;
                            if (formContent is { Length: > 0 })
                            {
                                var formSequence = ContentReader.ReadContent(formContent);
                                var before = removed;
                                Walk(
                                    formSequence,
                                    formResources,
                                    combinedForForm,
                                    masks,
                                    pageHeight,
                                    depth + 1,
                                    visited,
                                    ref removed);
                                if (removed > before)
                                {
                                    form.Stream!.Value = formSequence.ToContent();
                                    form.Elements.Remove("/Filter");
                                    form.Elements.Remove("/DecodeParms");
                                }
                            }
                        }
                    }
                    break;
                case "Tj":
                case "TJ":
                    if (IsInside(tm, ctm, masks, pageHeight))
                    {
                        removeAt.Add(index);
                    }
                    break;
                case "'":
                case "\"":
                    // 引号算子先换行再显示：保留换行，只把显示内容清空。
                    tlm = Multiply(Translate(0, -leading), tlm);
                    tm = tlm;
                    if (IsInside(tm, ctm, masks, pageHeight))
                    {
                        ClearStrings(op);
                        removed++;
                    }
                    break;
            }
        }

        for (var index = removeAt.Count - 1; index >= 0; index--)
        {
            sequence.RemoveAt(removeAt[index]);
            removed++;
        }
    }

    private static bool IsInside(
        XMatrix tm,
        XMatrix ctm,
        IReadOnlyList<ScreenRect> masks,
        double pageHeight)
    {
        var x = tm.OffsetX;
        var y = tm.OffsetY;
        var px = (ctm.M11 * x) + (ctm.M21 * y) + ctm.OffsetX;
        var py = (ctm.M12 * x) + (ctm.M22 * y) + ctm.OffsetY;
        var top = pageHeight - py;
        foreach (var mask in masks)
        {
            if (px >= mask.Left - 1 &&
                px <= mask.Right + 1 &&
                top >= mask.Top - 1 &&
                top <= mask.Bottom + 1)
            {
                return true;
            }
        }

        return false;
    }

    private static PdfDictionary? ResolveForm(PdfDictionary resources, string name)
    {
        var xobjects = resources.Elements.GetDictionary("/XObject");
        if (xobjects is null)
        {
            return null;
        }

        var item = xobjects.Elements.GetObject(name);
        var form = item as PdfDictionary;
        return form?.Elements.GetName("/Subtype")?.TrimStart('/') == "Form"
            ? form
            : null;
    }

    private static void ClearStrings(COperator op)
    {
        for (var index = 0; index < op.Operands.Count; index++)
        {
            if (op.Operands[index] is CString value)
            {
                value.Value = string.Empty;
            }
        }
    }

    private static XMatrix ToMatrix(CSequence operands) =>
        new(
            Number(operands, 0),
            Number(operands, 1),
            Number(operands, 2),
            Number(operands, 3),
            Number(operands, 4),
            Number(operands, 5));

    private static double Number(CSequence operands, int index) =>
        index < operands.Count && operands[index] is CNumber number
            ? number switch
            {
                CInteger integer => integer.Value,
                CReal real => real.Value,
                _ => 0
            }
            : 0;

    private static XMatrix Translate(double x, double y) => new(1, 0, 0, 1, x, y);

    private static XMatrix Multiply(XMatrix left, XMatrix right) =>
        new(
            (left.M11 * right.M11) + (left.M12 * right.M21),
            (left.M11 * right.M12) + (left.M12 * right.M22),
            (left.M21 * right.M11) + (left.M22 * right.M21),
            (left.M21 * right.M12) + (left.M22 * right.M22),
            (left.OffsetX * right.M11) + (left.OffsetY * right.M21) + right.OffsetX,
            (left.OffsetX * right.M12) + (left.OffsetY * right.M22) + right.OffsetY);
}
