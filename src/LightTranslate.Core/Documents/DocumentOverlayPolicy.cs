using System.Text;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Documents;

/// <summary>
/// 需要绘制的译文片段：块级译文，或块内保留下来的定位片段（行内公式、脚注标记）。
/// </summary>
public sealed record DocumentOverlayItem(
    string BlockId,
    DocumentBlockKind Kind,
    ScreenRect Rect,
    string Text,
    DocumentBlockStyle Style,
    double FontScale,
    bool IsOverflowing,
    int ReadingOrder)
{
    /// <summary>
    /// 绘制时是否严格限制在 <see cref="Rect"/> 内。
    /// 导出 PDF 的"按原文块排版"模式会打开它，避免译文压到下一块；
    /// 阅读器的顺栏模式仍允许向下微溢出，便于长段落阅读。
    /// </summary>
    public bool ClipToRect { get; init; }

    /// <summary>排版宽度；0 表示用 <see cref="Rect"/> 宽度。图片/表格旁的段落用更窄的宽度，
    /// 但 Rect 仍保持原块位置与宽度（锚点审计、遮盖矩形不受影响）。</summary>
    public double LayoutWidth { get; init; }

    /// <summary>排版时需要绕开的图片/表格/公式矩形（页面坐标）。</summary>
    public IReadOnlyList<ScreenRect> AvoidRects { get; init; } = [];

    /// <summary>
    /// 字号 → 行距的倍数。导出按块回填时用原文实测值（如 1.2），
    /// 阅读器顺栏模式保持默认 1.55 以便阅读。
    /// </summary>
    public double LineHeightRatio { get; init; } = 1.55;
}

/// <summary>
/// 需要被遮盖的矩形（原文文字所在位置）。遮盖只覆盖文字块，图片与表格框线不在其中。
/// </summary>
public sealed record DocumentOverlayMask(
    string BlockId,
    ScreenRect Rect);

/// <summary>
/// 一页的覆盖层：先画 <see cref="Masks"/>，再画 <see cref="Items"/>。
/// 图片与表格区域既不在遮盖里，也不在回填里，因此像素原样保留。
/// </summary>
public sealed record DocumentPageOverlay(
    int PageNumber,
    IReadOnlyList<DocumentOverlayMask> Masks,
    IReadOnlyList<DocumentOverlayItem> Items,
    IReadOnlyList<string> OverflowingBlockIds);

/// <summary>
/// 译文回填的排版模式。
/// </summary>
public enum DocumentOverlayLayoutMode
{
    /// <summary>
    /// 按栏顺次向下排（阅读器默认）：保证任意两段不重叠，长段落也能连续阅读。
    /// </summary>
    Reflow,

    /// <summary>
    /// 逐块回到原文块位置（导出 PDF 默认）：每个段落按原文段落框的左边、顶边与宽度
    /// 重新排版，对应 PDFMathTranslate 的按排版翻译（pdf2zh/converter.py 的段落重排
    /// 与 high_level.py 的 dual 原/译交替页）。
    /// </summary>
    PreserveBlock
}

/// <summary>
/// 覆盖层的几何策略：哪些块要遮盖、遮盖多大、译文放在哪、放不下时缩多少。
///
/// 缩放规则照抄 BabelDOC 的已验证做法（typesetting.py 的"从 1.0 起每步降到放得下"）：
/// 1.0 起，每步 −0.05，降到 0.6 之后每步 −0.1，下限 0.1；全文档取众数统一缩放，
/// 避免同一页字号忽大忽小。
/// </summary>
public static class DocumentOverlayPolicy
{
    /// <summary>
    /// 遮盖矩形相对块外扩的点数。必须盖住字形墨迹：行高按 1.45em 估，而块矩形
    /// 往往只包住字形主体（不含降部与行距），外扩太小会留下"原文从译文底下透出来"
    /// 的鬼影——实测外扩 1.2pt 时英文降部仍可见。
    /// 也不能太大：过大会吃掉相邻图注的线条与图像边缘。
    /// </summary>
    public const double MaskPaddingPoints = 2.5;

    /// <summary>与保留区域的最小间距：遮盖矩形不得压到图片或表格框线上。</summary>
    public const double MaskKeepOutPoints = 2.0;

    public const double MinFontScale = 0.62;

    /// <summary>小于这个缩放时优先向下扩框，而不是继续缩小字号。</summary>
    public const double ExpandBoxBelowScale = 0.7;

    /// <summary>全文档至少要有这个比例的块放得下，才采用该缩放档。</summary>
    public const double UniformScaleFitRatio = 0.9;

    /// <summary>行高按字号的这个倍数（与 <see cref="EstimateCapacity"/> 保持一致）。</summary>
    public const double LineHeightRatio = 1.45;

    /// <summary>两段译文之间的最小竖直间距（点）。</summary>
    public const double TextGapPoints = 2.0;

    /// <summary>译文段落相对遮盖区左右各留的空白（点）。</summary>
    public const double TextInsetPoints = 1.0;

    /// <summary>
    /// 窄块的译文最多按原块宽度的这个倍数排（上限仍是整栏宽）。
    /// 中文比英文占位宽，1.6 倍留出余量但不会把短块拉成满页宽。
    /// 只在**密排页面**上生效：页面松时整栏宽更好看。
    /// </summary>
    public const double NarrowBlockWidthFactor = 1.6;

    /// <summary>块数不超过这个值时算"页面松"（整页正文通常远多于此）。</summary>
    public const int RoomyPageBlockLimit = 24;

    /// <summary>原文块高度合计不足栏高的这个比例时算"页面松"。</summary>
    public const double RoomyPageFillRatio = 0.75;

    /// <summary>
    /// 一页的覆盖层。
    ///
    /// **1.8.0 的第一次实现是错的**：它把每段译文硬塞回原块的矩形里，放不下就把整个
    /// 文档统一缩到 0.2 倍（实测值），结果右页小得看不清、还和没盖住的原文叠字。
    ///
    /// 现在的做法是把译文**按栏重新排版**：
    /// 1. 遮盖矩形仍然精确盖住原文块（<see cref="ShouldCover"/> 的块一个不漏）；
    /// 2. 译文从每一栏的顶部开始顺次向下排（游标），因此**永远不会互相重叠**；
    /// 3. 字号只在 <see cref="MinFontScale"/>–1.0 之间取，宁可让长段落往下占地方，
    ///    也不缩成看不清的小字；
    /// 4. 单栏装不下的尾部记为溢出，交给 UI 标出来，而不是画到栏外。
    /// </summary>
    public static DocumentPageOverlay BuildPageOverlay(
        DocumentLayout layout,
        DocumentPageInfo page,
        double uniformFontScale = 1.0,
        DocumentOverlayLayoutMode layoutMode = DocumentOverlayLayoutMode.Reflow)
    {
        var blocks = layout.Blocks
            .Where(block => block.PageNumber == page.PageNumber)
            .OrderBy(block => block.ReadingOrder)
            .ToArray();

        var masks = new List<DocumentOverlayMask>();
        var items = new List<DocumentOverlayItem>();
        var overflowing = new List<string>();
        var scale = Math.Clamp(uniformFontScale, MinFontScale, 1.0);
        // 图片/表格/公式/代码块是"不可遮盖"区域：段落块与它们重叠时，遮盖矩形要
        // 切开绕开，否则阅读器右栏会把雷达图/表格整块刷白（导出也会误删图内文字）。
        var keepOuts = blocks
            .Where(block => block.Kind is DocumentBlockKind.Figure or
                DocumentBlockKind.Table or DocumentBlockKind.Formula or
                DocumentBlockKind.Code)
            .Select(block => block.Rect.Inflate(1))
            .ToArray();

        // ① 先决定遮盖哪些块。遮盖与排版分开：即使某段译文排不下，
        //    原文也必须被盖住，否则就会出现"中英叠字"。
        var covered = new List<DocumentBlock>();
        foreach (var block in blocks)
        {
            if (!ShouldCover(block))
            {
                continue;
            }

            var maskRect = block.Rect.Inflate(MaskPaddingPoints);
            foreach (var fragment in SubtractKeepOuts(maskRect, keepOuts))
            {
                masks.Add(new DocumentOverlayMask(block.Id, fragment));
            }

            covered.Add(block);
        }

        if (covered.Count == 0)
        {
            return new DocumentPageOverlay(page.PageNumber, masks, items, overflowing);
        }

        if (layoutMode == DocumentOverlayLayoutMode.PreserveBlock)
        {
            return BuildPreserveBlockOverlay(
                page,
                layout,
                covered,
                masks,
                scale);
        }

        // ② 按栏分配。有栏缝就按栏排，单栏文档就是"整页一栏"。
        //    注意 Detect 需要**词**而不是块，这里从块矩形重建"伪词"：
        //    覆盖层只需要栏的大致位置，不需要精确到词。
        var textTop = covered.Min(block => block.Rect.Top);
        var textBottom = covered.Max(block => block.Rect.Bottom);
        var pageRect = ScreenRect.FromBounds(
            0,
            Math.Max(0, textTop - TextGapPoints),
            page.Width,
            Math.Max(textBottom, textTop + 1));

        var bands = DocumentColumnPolicy.DetectBands(
            pageRect,
            covered.Select(block => new DocumentWord(
                block.Text,
                block.Rect,
                block.Style,
                false,
                false)).ToArray());

        var columns = BuildColumns(bands, pageRect, covered);
        // 判断这一页"松不松"：块少、且原文占的竖直空间远小于**页面**高度时，译文用整栏宽度。
        // 密排页面（整页正文）才按原块宽度限制窄块，免得把版面拉得七零八落。
        //
        // 注意参考高度必须是页面高度：pageRect 是按块的上下界裁出来的，
        // 拿它当分母会得到"块总是填满"的结论，roomy 永远是 false。
        var referenceHeight = page.Height > 0 ? page.Height : pageRect.Height;
        var roomy = covered.Count <= RoomyPageBlockLimit &&
            referenceHeight > 0 &&
            covered.Sum(block => block.Rect.Height) <= referenceHeight * RoomyPageFillRatio;
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i];
            var cursor = column.Rect.Top;
            // 排版下限取**页面**正文区的底边，而不是"块的上下界"。
            // 用块的上下界会把可用高度压成几十点，于是每段译文都被判定装不下、
            // 一路缩到字号下限——实测就是这样在只占半页的文档上得到 0.62 倍的。
            var bottomMargin = page.Height > 0
                ? page.Height * (1 - TextAreaHeightRatio)
                : 0;
            var limit = page.Height > 0
                ? page.Height - bottomMargin
                : pageRect.Bottom;
            limit = Math.Max(limit, cursor + 1);
            foreach (var block in column.Blocks)
            {
                var translated = RestoreInlineSpans(
                    block.Translation ?? string.Empty,
                    block.Spans);
                if (translated.Length == 0)
                {
                    continue;
                }

                var baseFont = block.Style.FontSize > 0
                    ? block.Style.FontSize
                    : layout.BodyFontSize;
                if (baseFont <= 0)
                {
                    baseFont = 10.0;
                }

                // 译文列宽：整栏宽（减去左右留白），但**密排页面上的窄块不再被拉成满页宽**。
                // 作者块、图注这类只有一行的块，按整栏宽排会把一行 60 字摊成一整行，
                // 既失去原版面的层次，也会把文字排出页面外。页面松（块少、留白多）时
                // 用整栏宽最好看，因此这里按"页面松紧"决定是否限制窄块。
                var columnInner = Math.Max(1, column.Rect.Width - (TextInsetPoints * 2));
                var width = columnInner;
                if (!roomy)
                {
                    var natural = Math.Max(
                        block.Rect.Width * NarrowBlockWidthFactor,
                        block.Style.FontSize > 0 ? block.Style.FontSize * 4 : 0);
                    width = Math.Min(columnInner, natural);
                }

                if (width <= 0)
                {
                    width = columnInner;
                }

                var left = column.Rect.Left + TextInsetPoints;
                // 越界保护：任何情况下都不让文字排到页面外。
                if (left + width > column.Rect.Right)
                {
                    width = Math.Max(1, column.Rect.Right - left);
                }

                // 游标与本块原位置取较大者：正常版面里译文回到原来的纵向位置
                // （按原文排版），只有译文比原块高、压到下一块时才顺延，绝不重叠。
                var top = Math.Min(
                    limit - 1,
                    Math.Max(cursor, block.Rect.Top));
                top = Math.Max(top, 0);
                var available = limit - top;
                var placed = Typeset(translated, baseFont, scale, width, available);
                var rect = ScreenRect.FromBounds(
                    left,
                    top,
                    left + width,
                    Math.Min(limit, top + placed.Height));

                items.Add(new DocumentOverlayItem(
                    block.Id,
                    block.Kind,
                    rect,
                    translated,
                    block.Style,
                    placed.Scale,
                    placed.Overflowing,
                    block.ReadingOrder));

                if (placed.Overflowing)
                {
                    overflowing.Add(block.Id);
                }

                cursor = rect.Bottom + TextGapPoints;
            }
        }

        return new DocumentPageOverlay(page.PageNumber, masks, items, overflowing);
    }

    /// <summary>
    /// 把一页分成若干"排版栏"。有可靠栏缝时按栏，否则整页一栏。
    ///
    /// 栏的横向边界取自栏缝（<see cref="DocumentColumnLayout.Columns"/>），纵向一律用
    /// 整页正文区——这样同一根栏在多个纵向分段（标题段、正文段）里是**同一栏**，
    /// 译文可以跨段连续往下排。
    /// </summary>
    private static IReadOnlyList<OverlayColumn> BuildColumns(
        IReadOnlyList<DocumentBandLayout> bands,
        ScreenRect pageRect,
        IReadOnlyList<DocumentBlock> covered)
    {
        var ordered = covered
            .OrderBy(block => block.ReadingOrder)
            .ToArray();

        // 先看整页有没有可靠的栏缝结构（取第一个分栏段的栏定义）。
        var layout = bands
            .Select(band => band.Columns)
            .FirstOrDefault(columns => columns.IsMultiColumn);
        if (layout is null || layout.Columns.Count == 0)
        {
            // 单栏页不能直接用整页宽度排：pageRect 的左边是 0，译文会贴到纸边、
            // 丢掉原文的左右页边距。这里收回原文块实际占据的横向范围。
            return [new OverlayColumn(TextAreaRect(pageRect, ordered), ordered)];
        }

        var columns = new List<OverlayColumn>();
        foreach (var column in layout.Columns)
        {
            var rect = ScreenRect.FromBounds(
                column.Left,
                pageRect.Top,
                column.Right,
                pageRect.Bottom);
            var inColumn = ordered
                .Where(block => block.Rect.CenterX >= column.Left &&
                    block.Rect.CenterX <= column.Right)
                .ToArray();
            if (inColumn.Length == 0)
            {
                continue;
            }

            columns.Add(new OverlayColumn(rect, inColumn));
        }

        // 栏外的块（通栏标题、跨栏宽图注）：放在第一栏，按阅读顺序插在最前。
        var inAnyColumn = columns
            .SelectMany(column => column.Blocks)
            .Select(block => block.Id)
            .ToHashSet(StringComparer.Ordinal);
        var loose = ordered
            .Where(block => !inAnyColumn.Contains(block.Id))
            .ToArray();
        if (loose.Length > 0 && columns.Count > 0)
        {
            columns[0] = columns[0] with
            {
                Blocks = loose
                    .Concat(columns[0].Blocks)
                    .OrderBy(block => block.ReadingOrder)
                    .ToArray()
            };
        }

        return columns.Count > 0
            ? columns
            : [new OverlayColumn(TextAreaRect(pageRect, ordered), ordered)];
    }

    /// <summary>
    /// 把译文里的 <c>$…$</c> 行内公式替换回抽取层保存的**原公式文字**（不重绘公式、
    /// 也不让模型改写公式内容）。没有对应片段时保留原文；未闭合的 <c>$</c> 原样保留。
    /// 与 pdf2zh 的 <c>{vN}</c> 占位符同思路：公式只搬运，不翻译。
    /// </summary>
    public static string RestoreInlineSpans(
        string translation,
        IReadOnlyList<DocumentTextSpan> spans)
    {
        if (string.IsNullOrEmpty(translation) ||
            spans.Count == 0 ||
            !translation.Contains('$', StringComparison.Ordinal))
        {
            return translation;
        }

        var formulas = spans
            .Where(span => span.Kind is DocumentSpanKind.InlineFormula or
                DocumentSpanKind.Unresolved)
            .ToArray();
        if (formulas.Length == 0)
        {
            return translation;
        }

        var builder = new StringBuilder(translation.Length);
        var formulaIndex = 0;
        var position = 0;
        while (position < translation.Length)
        {
            var open = translation.IndexOf('$', position);
            if (open < 0)
            {
                builder.Append(translation, position, translation.Length - position);
                break;
            }

            builder.Append(translation, position, open - position);
            if (open + 1 < translation.Length && translation[open + 1] == '$')
            {
                // 独立公式 $$…$$：整段替换，避免把空 $ 对当成行内公式。
                var closeDisplay = translation.IndexOf("$$", open + 2, StringComparison.Ordinal);
                if (closeDisplay < 0)
                {
                    builder.Append(translation, open, translation.Length - open);
                    break;
                }

                builder.Append(formulaIndex < formulas.Length
                    ? formulas[formulaIndex].Text
                    : translation[(open + 2)..closeDisplay]);
                formulaIndex++;
                position = closeDisplay + 2;
                continue;
            }

            var close = translation.IndexOf('$', open + 1);
            if (close < 0)
            {
                builder.Append(translation, open, translation.Length - open);
                break;
            }

            builder.Append(formulaIndex < formulas.Length
                ? formulas[formulaIndex].Text
                : translation[(open + 1)..close]);
            formulaIndex++;
            position = close + 1;
        }

        return builder.ToString();
    }

    /// <summary>
    /// 导出 PDF 的"按原文排版"回填：每个段落从原块的左边、顶边开始，按原块宽度重排；
    /// 向下空间取"下一个横向重叠块的上沿"与页面底边的较小者。字号从
    /// <paramref name="preferredScale"/> 起按 <see cref="TypesetStep"/> 递减到
    /// <see cref="MinFontScale"/>，仍放不下就按可容纳行数截断并标记溢出。
    ///
    /// 对应上游 PDFMathTranslate：pdf2zh/converter.py 的段落重排（从段落 x0/x1 重绘、
    /// 只在放不下时压行距）与 high_level.py 的 dual 原/译交替页；缩放下限与"放不下
    /// 就截断/标记"沿用本仓库 BabelDOC 式策略，避免整页缩到看不清。
    /// </summary>
    private static DocumentPageOverlay BuildPreserveBlockOverlay(
        DocumentPageInfo page,
        DocumentLayout layout,
        IReadOnlyList<DocumentBlock> covered,
        List<DocumentOverlayMask> masks,
        double preferredScale)
    {
        var items = new List<DocumentOverlayItem>(covered.Count);
        var overflowing = new List<string>();
        var ordered = covered.OrderBy(block => block.ReadingOrder).ToArray();
        var pageBottom = PreserveBlockPageBottom(page);
        // 图片/表格/公式是"不可写字"区域：段落与它们重叠时把段落收窄到旁边，
        // 否则译文会横穿插图（MMSPEC 第 2 页的雷达图就是被正文压住的）。
        var obstacles = layout.Blocks
            .Where(block => block.PageNumber == page.PageNumber &&
                block.Kind is DocumentBlockKind.Figure or DocumentBlockKind.Table or
                    DocumentBlockKind.Code or DocumentBlockKind.Formula)
            .Select(block => block.Rect)
            .ToArray();
        double? listCursor = null;
        foreach (var block in ordered)
        {
            var translated = RestoreInlineSpans(
                (block.Translation ?? string.Empty).Trim(),
                block.Spans);
            if (translated.Length == 0)
            {
                continue;
            }

            var baseFont = block.Style.FontSize > 0
                ? block.Style.FontSize
                : layout.BodyFontSize;
            if (baseFont <= 0)
            {
                baseFont = 10.0;
            }

            // 导出对照页要求"逐段对照"：横向也从原块左缘开始，不做 1pt 内缩。
            var left = block.Rect.Left;
            var right = block.Rect.Right;
            if (right - left < baseFont)
            {
                right = left + Math.Max(baseFont, block.Rect.Width);
            }

            var narrowed = AvoidObstacles(
                left,
                right,
                block.Rect.Top,
                block.Rect.Bottom,
                baseFont,
                obstacles);
            var width = Math.Max(1, right - left);
            var layoutWidth = narrowed.Right - left >= baseFont * 3
                ? Math.Min(width, narrowed.Right - left)
                : width;
            var top = block.Rect.Top;
            if (block.Kind == DocumentBlockKind.ListItem && listCursor is double cursor)
            {
                // 列表项按顺序往下排，而不是各自钉在原行位置：中文长度一变就会叠在一起。
                top = Math.Max(top, cursor);
            }

            // 下方空间：同页、横向有重叠、位于本块下方的最近块上沿；没有就排到页底。
            var limit = pageBottom;
            foreach (var other in ordered)
            {
                if (ReferenceEquals(other, block) ||
                    other.Rect.Top <= top + 0.5 ||
                    other.Rect.Right <= block.Rect.Left + 0.5 ||
                    other.Rect.Left >= block.Rect.Right - 0.5)
                {
                    continue;
                }

                limit = Math.Min(limit, other.Rect.Top - TextGapPoints);
            }

            // 中文正文用 1.4 倍行距（PDFMathTranslate 对 zh 的默认值），放不下时先压行距
            // 到 1.0，再考虑缩字号；原论文英文的 1.1–1.2 行距直接套到中文会显得过密。
            const double chineseLineHeight = 1.4;
            var minimum = baseFont * chineseLineHeight;
            // PDFMathTranslate 用原段落框高度作为排版上限：译文必须在原段落的高度里，
            // 放不下先压行距（1.4→1.0）再缩字号，而不是向下侵占段间距。
            var gap = Math.Max(minimum, limit - top);
            var available = block.Rect.Height >= minimum
                ? Math.Min(gap, block.Rect.Height)
                : gap;
            var placed = Typeset(
                translated,
                baseFont,
                preferredScale,
                layoutWidth,
                available,
                chineseLineHeight,
                compressLineHeight: true);
            var rect = ScreenRect.FromBounds(
                left,
                top,
                left + width,
                top + placed.Height);
            items.Add(new DocumentOverlayItem(
                block.Id,
                block.Kind,
                rect,
                translated,
                block.Style,
                placed.Scale,
                placed.Overflowing,
                block.ReadingOrder)
            {
                ClipToRect = true,
                LineHeightRatio = placed.LineHeightRatio,
                LayoutWidth = layoutWidth,
                AvoidRects = obstacles
                    .Where(obstacle => obstacle.Bottom > block.Rect.Top &&
                        obstacle.Top < block.Rect.Bottom)
                    .ToArray()
            });
            if (placed.Overflowing)
            {
                overflowing.Add(block.Id);
            }

            listCursor = block.Kind == DocumentBlockKind.ListItem
                ? rect.Bottom + TextGapPoints
                : null;
        }

        return new DocumentPageOverlay(page.PageNumber, masks, items, overflowing);
    }

    /// <summary>
    /// 从遮盖矩形里抠掉图片/表格/公式区域，返回若干互不重叠的碎片。
    /// </summary>
    private static IReadOnlyList<ScreenRect> SubtractKeepOuts(
        ScreenRect mask,
        IReadOnlyList<ScreenRect> keepOuts)
    {
        var fragments = new List<ScreenRect> { mask };
        foreach (var keepOut in keepOuts)
        {
            var next = new List<ScreenRect>();
            foreach (var fragment in fragments)
            {
                next.AddRange(Subtract(fragment, keepOut));
            }

            fragments = next;
        }

        return fragments
            .Where(rect => rect.Width > 1 && rect.Height > 1)
            .ToArray();
    }

    private static IEnumerable<ScreenRect> Subtract(ScreenRect source, ScreenRect cut)
    {
        var left = Math.Max(source.Left, cut.Left);
        var right = Math.Min(source.Right, cut.Right);
        var top = Math.Max(source.Top, cut.Top);
        var bottom = Math.Min(source.Bottom, cut.Bottom);
        if (left >= right || top >= bottom)
        {
            yield return source;
            yield break;
        }

        if (top > source.Top)
        {
            yield return ScreenRect.FromBounds(source.Left, source.Top, source.Right, top);
        }

        if (bottom < source.Bottom)
        {
            yield return ScreenRect.FromBounds(source.Left, bottom, source.Right, source.Bottom);
        }

        if (left > source.Left)
        {
            yield return ScreenRect.FromBounds(source.Left, top, left, bottom);
        }

        if (right < source.Right)
        {
            yield return ScreenRect.FromBounds(right, top, source.Right, bottom);
        }
    }

    /// <summary>
    /// 把段落可用宽度收窄到图片/表格/公式旁边：优先保留左侧文字带，必要时保留右侧。
    /// 只处理与段落纵向重叠的保留区域，避免译文横穿插图。
    /// </summary>
    private static (double Left, double Right) AvoidObstacles(
        double left,
        double right,
        double top,
        double bottom,
        double fontSize,
        IReadOnlyList<ScreenRect> obstacles)
    {
        const double gap = 3;
        var resultLeft = left;
        var resultRight = right;
        foreach (var obstacle in obstacles)
        {
            if (obstacle.Bottom <= top || obstacle.Top >= bottom ||
                obstacle.Right <= resultLeft || obstacle.Left >= resultRight)
            {
                continue;
            }

            if (obstacle.Left > resultLeft + (fontSize * 2) &&
                obstacle.Left < resultRight)
            {
                resultRight = Math.Min(resultRight, obstacle.Left - gap);
            }
            else if (obstacle.Right < resultRight - (fontSize * 2) &&
                obstacle.Right > resultLeft)
            {
                resultLeft = Math.Max(resultLeft, obstacle.Right + gap);
            }
        }

        return (resultLeft, resultRight);
    }

    /// <summary>导出按块回填时的页面底边：留 3% 页高，避免译文排进页码/页脚区域。</summary>
    private static double PreserveBlockPageBottom(DocumentPageInfo page) =>
        page.Height > 0
            ? page.Height * 0.97
            : double.PositiveInfinity;

    /// <summary>
    /// 导出按块回填时的行高，与 PdfFlowLayout 的绘制行高一致；
    /// 用同一比例估算高度，裁剪位置才不会被低估。
    /// </summary>
    private const double PreserveBlockLineHeightRatio = 1.55;

    /// <summary>
    /// 由原文块反推正文左右边界。左边取最靠左的块、右边取最靠右的块；
    /// 块贴边或宽度异常（不足 24 点）时退回整页矩形，避免把译文挤成一条。
    /// </summary>
    private static ScreenRect TextAreaRect(
        ScreenRect pageRect,
        IReadOnlyList<DocumentBlock> covered)
    {
        if (covered.Count == 0)
        {
            return pageRect;
        }

        var left = covered.Min(block => block.Rect.Left);
        var right = covered.Max(block => block.Rect.Right);
        if (!double.IsFinite(left) ||
            !double.IsFinite(right) ||
            right - left < 24)
        {
            return pageRect;
        }

        return ScreenRect.FromBounds(
            left,
            pageRect.Top,
            right,
            pageRect.Bottom);
    }

    /// <summary>
    /// 在给定宽度与高度内排出译文：先试 1.0 倍，再按 <see cref="TypesetStep"/> 递减到
    /// <see cref="MinFontScale"/>；仍然放不下就按可容纳的行数截断并标记溢出。
    /// </summary>
    private static TypesetResult Typeset(
        string text,
        double baseFontSize,
        double preferredScale,
        double width,
        double available,
        double lineHeightRatio = LineHeightRatio,
        bool compressLineHeight = false)
    {
        if (width <= 0 || available <= 0)
        {
            return new TypesetResult(preferredScale, 0, true, lineHeightRatio);
        }

        for (var scale = preferredScale; scale >= MinFontScale - 0.0001; scale -= TypesetStep)
        {
            var fontSize = baseFontSize * scale;
            var lines = DocumentTextBlockBuilder.WrapText(text, fontSize, width);
            var ratio = lineHeightRatio;

            // PDFMathTranslate 的 zh 排法：字号不动，行距从 1.4 每步 −0.05 压到 1.0；
            // 这样译文与原文字号一致，只是行距更紧凑，不会一上来就缩成小字。
            while (true)
            {
                var height = lines.Count * fontSize * ratio;
                if (height <= available)
                {
                    return new TypesetResult(Math.Round(scale, 3), height, false, Math.Round(ratio, 3));
                }

                if (!compressLineHeight || ratio <= 1.0 + 0.0001)
                {
                    break;
                }

                ratio = Math.Max(1.0, ratio - 0.05);
            }
        }

        // 最小可读字号 + 1.0 行距仍放不下：按能排下的行数截断（调用方会标为溢出）。
        var floorRatio = compressLineHeight ? 1.0 : lineHeightRatio;
        var floorFont = baseFontSize * MinFontScale;
        var floorLines = DocumentTextBlockBuilder.WrapText(text, floorFont, width);
        var capacity = Math.Max(
            1,
            (int)Math.Floor(available / (floorFont * floorRatio)));
        var used = Math.Min(capacity, floorLines.Count);
        return new TypesetResult(
            MinFontScale,
            used * floorFont * floorRatio,
            floorLines.Count > used,
            floorRatio);
    }

    /// <summary>缩放档的递减步长。</summary>
    public const double TypesetStep = 0.04;

    private sealed record OverlayColumn(
        ScreenRect Rect,
        IReadOnlyList<DocumentBlock> Blocks);

    private sealed record TypesetResult(
        double Scale,
        double Height,
        bool Overflowing,
        double LineHeightRatio);

    /// <summary>
    /// 只有"会被译文替换"的块才遮盖：图片、表格、代码、公式、参考文献、失败与未翻译的块
    /// 都保持原像素。
    /// </summary>
    public static bool ShouldCover(DocumentBlock block) =>
        block.Status == DocumentBlockStatus.Done &&
        !string.IsNullOrWhiteSpace(block.Translation) &&
        !DocumentBlockClassifier.IsSkipped(block.Kind);

    /// <summary>
    /// 粗略估计译文是否装不下原块。
    ///
    /// 判据要与**排版方式**一致：译文现在按"整栏宽度"重排（见
    /// <see cref="BuildPageOverlay"/>），所以这里也按整栏宽度折行，
    /// 再看行高总和是否超过原块高度。旧实现按块自身的矩形宽度算，对"窄而高"的
    /// 段落块（真实论文里的双栏正文）会严重高估溢出，把统一缩放档一路压到下限。
    /// </summary>
    public static bool IsOverflowing(
        DocumentBlock block,
        string translation,
        double fontScale,
        double columnWidth = 0)
    {
        if (block.Rect.Width <= 0 || block.Rect.Height <= 0)
        {
            return false;
        }

        var fontSize = block.Style.FontSize > 0
            ? block.Style.FontSize
            : 10.0;
        var effective = fontSize * fontScale;
        var width = columnWidth > 0
            ? columnWidth - (TextInsetPoints * 2)
            : block.Rect.Width;
        if (width <= 0)
        {
            return false;
        }

        var lines = DocumentTextBlockBuilder.CountWrappedLines(
            translation,
            effective,
            width);
        var needed = lines * effective * LineHeightRatio;
        return needed > block.Rect.Height;
    }

    /// <summary>
    /// 估算矩形内能放下的"等宽字符数"，行高按 1.45 倍字号。
    /// </summary>
    public static double EstimateCapacity(ScreenRect rect, double fontSize)
    {
        if (fontSize <= 0)
        {
            return 0;
        }

        var lineHeight = fontSize * 1.45;
        var lines = Math.Max(1, Math.Floor(rect.Height / lineHeight));
        var charsPerLine = rect.Width / fontSize;
        return lines * charsPerLine;
    }

    /// <summary>
    /// 估算文本占用的"等宽字符数"：CJK 记 1.7，大写拉丁记 1.1，空白记 0.5，其余记 1.0。
    /// </summary>
    public static double EstimateTextWidth(string text, double fontSize)
    {
        if (string.IsNullOrEmpty(text) || fontSize <= 0)
        {
            return 0;
        }

        double units = 0;
        foreach (var value in text)
        {
            units += value switch
            {
                ' ' or '\t' => 0.5,
                _ when DocumentTextBlockBuilder.IsCjk(value) => 1.7,
                _ when char.IsUpper(value) => 1.1,
                _ => 1.0
            };
        }

        return units;
    }

    /// <summary>
    /// 全文档统一缩放档：取"能让绝大多数页放得下"的最大档位，使视觉上字号一致。
    /// 下限是 <see cref="MinFontScale"/>——宁可让长段落顺栏往下排，也不缩成看不清的小字。
    ///
    /// 判据必须与排版方式一致：译文是**按栏顺次向下排**的，所以这里也按整栏宽度折行、
    /// 按阅读顺序累加高度，看是否排得进页面正文区（而不是逐块跟原块的小矩形比高度，
    /// 那会把正常的双栏正文判成溢出，把缩放档一路压到下限）。
    /// </summary>
    public static double ComputeUniformFontScale(DocumentLayout layout)
    {
        var done = layout.Blocks
            .Where(ShouldCover)
            .ToArray();
        if (done.Length == 0)
        {
            return 1.0;
        }

        var columnWidth = InferColumnWidth(layout, done);
        // 页高优先用 layout.Pages；缺页面记录时（单元测试、手工拼的布局）**不能**
        // 用"块的下界"当页高——那等于把问题问回它自己：块越靠上，可用高度越小，
        // 于是一段普通译文也会被判成排不下、整篇缩到下限。退化成保守但真实的页高。
        var heightByPage = new Dictionary<int, double>();
        foreach (var group in done.GroupBy(block => block.PageNumber))
        {
            heightByPage[group.Key] = group.Max(block => block.Rect.Bottom);
        }

        var hasPageRecords = layout.Pages.Any(page => page.Height > 0);
        foreach (var page in layout.Pages)
        {
            if (page.Height > 0)
            {
                heightByPage[page.PageNumber] = page.Height;
            }
        }

        if (!hasPageRecords)
        {
            foreach (var pageNumber in heightByPage.Keys.ToArray())
            {
                heightByPage[pageNumber] = Math.Max(
                    heightByPage[pageNumber],
                    FallbackPageHeightPoints);
            }
        }

        var byPage = done
            .GroupBy(block => block.PageNumber)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(block => block.ReadingOrder).ToArray());

        var scale = 1.0;
        while (scale > MinFontScale)
        {
            var fits = 0;
            foreach (var (pageNumber, pageHeight) in heightByPage)
            {
                if (!byPage.TryGetValue(pageNumber, out var onPage))
                {
                    continue;
                }

                if (FitsPage(onPage, pageHeight, layout, columnWidth, scale))
                {
                    fits++;
                }
            }

            if (heightByPage.Count == 0 ||
                fits >= heightByPage.Count * UniformScaleFitRatio)
            {
                return Math.Round(scale, 2);
            }

            scale = Math.Round(scale - 0.05, 2);
        }

        return MinFontScale;
    }

    /// <summary>一页的译文按栏顺次排下来，是否排得进正文区。</summary>
    private static bool FitsPage(
        IReadOnlyList<DocumentBlock> blocks,
        double pageHeight,
        DocumentLayout layout,
        double columnWidth,
        double scale)
    {
        var availableHeight = pageHeight;
        if (availableHeight <= 0)
        {
            return true;
        }

        double used = 0;
        foreach (var block in blocks)
        {
            var text = block.Translation ?? string.Empty;
            var fontSize = (block.Style.FontSize > 0
                ? block.Style.FontSize
                : layout.BodyFontSize) * scale;
            if (fontSize <= 0)
            {
                fontSize = 10 * scale;
            }

            var lines = DocumentTextBlockBuilder.CountWrappedLines(
                text,
                fontSize,
                Math.Max(1, columnWidth - (TextInsetPoints * 2)));
            used += (lines * fontSize * LineHeightRatio) + TextGapPoints;
        }

        // 留出上下边距：正文区不可能占满整页。
        var usable = availableHeight * TextAreaHeightRatio;
        return used <= usable;
    }

    /// <summary>正文区高度占整页高度的比例（经验值：论文上下边距合计约两成）。</summary>
    public const double TextAreaHeightRatio = 0.82;

    /// <summary>
    /// 布局里没有页面记录时用的兜底页高（点）。取 A4 短边的保守值：只用于
    /// "能不能排下"的量级判断，不需要等于真实页高。
    /// </summary>
    public const double FallbackPageHeightPoints = 700;

    /// <summary>
    /// 推断正文栏宽：按页把块的中心 x 聚成 1–3 组，取"块数最多的一组"的宽度中位数。
    /// 单栏文档得到的就是正文宽度。
    /// </summary>
    private static double InferColumnWidth(
        DocumentLayout layout,
        IReadOnlyList<DocumentBlock> done)
    {
        var widths = new List<double>();
        foreach (var page in layout.Pages)
        {
            var onPage = done
                .Where(block => block.PageNumber == page.PageNumber)
                .ToArray();
            if (onPage.Length == 0)
            {
                continue;
            }

            // 以整页中线为界分左右两组（双栏论文的典型形态）；单栏文档会落进同一组。
            var center = page.Width / 2;
            var left = onPage
                .Where(block => block.Rect.CenterX <= center)
                .ToArray();
            var right = onPage
                .Where(block => block.Rect.CenterX > center)
                .ToArray();
            var group = left.Length >= right.Length ? left : right;
            foreach (var block in group)
            {
                widths.Add(block.Rect.Width);
            }
        }

        if (widths.Count == 0)
        {
            return 0;
        }

        widths.Sort();
        return widths[widths.Count / 2];
    }

    /// <summary>
    /// 遮盖矩形不得与"保留区域"（图片、表格）相交：大部分压在保留区域上说明这个块
    /// 本来就不该被遮盖（返回空矩形，调用方跳过）；少量相交则收缩到区域右侧之外。
    /// </summary>
    public static ScreenRect ConstrainMask(
        ScreenRect mask,
        IReadOnlyList<ScreenRect> protectedRegions)
    {
        var result = mask;
        foreach (var region in protectedRegions)
        {
            if (!result.IntersectsWith(region))
            {
                continue;
            }

            if (result.OverlapRatio(region) >= 0.5)
            {
                return ScreenRect.Empty;
            }

            result = ScreenRect.FromBounds(
                Math.Max(result.Left, region.Right + MaskKeepOutPoints),
                result.Top,
                result.Right,
                result.Bottom);
        }

        return result.IsEmpty ? ScreenRect.Empty : result;
    }
}
