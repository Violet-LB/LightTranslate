using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;

namespace LightTranslate.Core.Tests.Documents;

/// <summary>
/// 覆盖层几何：遮盖条件、统一缩放档、遮盖与保留区域（图片/表格）的关系。
/// </summary>
public sealed class DocumentOverlayPolicyTests
{
    private static DocumentBlock Block(
        string id,
        DocumentBlockKind kind,
        DocumentBlockStatus status,
        string? translation,
        ScreenRect rect,
        double fontSize = 10,
        int readingOrder = 0) =>
        new()
        {
            Id = id,
            PageNumber = 1,
            Rect = rect,
            Kind = kind,
            Text = "source text",
            Style = new DocumentBlockStyle(fontSize),
            ReadingOrder = readingOrder,
            Translation = translation,
            Status = status
        };

    private static DocumentBlock DoneBody(
        string id,
        string? translation,
        ScreenRect rect,
        int readingOrder = 0,
        double fontSize = 10) =>
        Block(
            id,
            DocumentBlockKind.Body,
            DocumentBlockStatus.Done,
            translation,
            rect,
            fontSize,
            readingOrder);

    // ── ShouldCover ────────────────────────────────────────────────────

    [Fact]
    public void ShouldCover_DoneBodyBlockWithTranslation_IsTrue() =>
        Assert.True(DocumentOverlayPolicy.ShouldCover(DoneBody(
            "p1-b0",
            "读出性能……",
            ScreenRect.FromBounds(72, 100, 448, 115))));

    [Theory]
    [InlineData(DocumentBlockStatus.Pending)]
    [InlineData(DocumentBlockStatus.Translating)]
    [InlineData(DocumentBlockStatus.Failed)]
    [InlineData(DocumentBlockStatus.Skipped)]
    public void ShouldCover_NotDoneBlock_IsFalse(DocumentBlockStatus status) =>
        Assert.False(DocumentOverlayPolicy.ShouldCover(Block(
            "p1-b0",
            DocumentBlockKind.Body,
            status,
            "读出性能……",
            ScreenRect.FromBounds(72, 100, 448, 115))));

    [Fact]
    public void ShouldCover_DoneBlockWithoutTranslation_IsFalse() =>
        Assert.False(DocumentOverlayPolicy.ShouldCover(DoneBody(
            "p1-b0",
            "   ",
            ScreenRect.FromBounds(72, 100, 448, 115))));

    [Theory]
    [InlineData(DocumentBlockKind.Table)]
    [InlineData(DocumentBlockKind.Figure)]
    [InlineData(DocumentBlockKind.Code)]
    [InlineData(DocumentBlockKind.Formula)]
    [InlineData(DocumentBlockKind.Reference)]
    public void ShouldCover_SkippedKinds_AreNeverCovered(DocumentBlockKind kind) =>
        Assert.False(DocumentOverlayPolicy.ShouldCover(Block(
            "p1-b0",
            kind,
            DocumentBlockStatus.Done,
            "译文",
            ScreenRect.FromBounds(72, 100, 448, 115))));

    [Theory]
    [InlineData(DocumentBlockKind.FigureCaption)]
    [InlineData(DocumentBlockKind.TableCaption)]
    [InlineData(DocumentBlockKind.TableNote)]
    [InlineData(DocumentBlockKind.Heading)]
    [InlineData(DocumentBlockKind.ListItem)]
    [InlineData(DocumentBlockKind.Quote)]
    public void ShouldCover_TranslatableKinds_AreCovered(DocumentBlockKind kind) =>
        Assert.True(DocumentOverlayPolicy.ShouldCover(Block(
            "p1-b0",
            kind,
            DocumentBlockStatus.Done,
            "译文",
            ScreenRect.FromBounds(72, 100, 448, 115))));

    // ── BuildPageOverlay ───────────────────────────────────────────────

    [Fact]
    public void BuildPageOverlay_OnlyCoversTranslatedBlocksOnTheRequestedPage()
    {
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody("p1-b0", "译文一", ScreenRect.FromBounds(72, 100, 448, 115)),
                Block(
                    "p1-b1",
                    DocumentBlockKind.Table,
                    DocumentBlockStatus.Skipped,
                    null,
                    ScreenRect.FromBounds(72, 200, 448, 260)),
                DoneBody(
                    "p2-b0",
                    "第二页译文",
                    ScreenRect.FromBounds(72, 100, 448, 115)) with
                {
                    Id = "p2-b0",
                    PageNumber = 2
                }
            ]
        };
        var page = new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842));

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(layout, page);

        var mask = Assert.Single(overlay.Masks);
        Assert.Equal("p1-b0", mask.BlockId);
        Assert.Equal(72 - DocumentOverlayPolicy.MaskPaddingPoints, mask.Rect.Left, 3);
        Assert.Equal(115 + DocumentOverlayPolicy.MaskPaddingPoints, mask.Rect.Bottom, 3);
        var item = Assert.Single(overlay.Items);
        Assert.Equal("译文一", item.Text);
        Assert.Empty(overlay.OverflowingBlockIds);
    }

    [Fact]
    public void BuildPageOverlay_DoneBlockWithoutTranslation_IsNotCovered()
    {
        // 没有译文的块保持原像素：既不遮盖也不回填。
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody("p1-b0", null, ScreenRect.FromBounds(72, 100, 448, 115))
            ]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)));

        Assert.Empty(overlay.Masks);
        Assert.Empty(overlay.Items);
    }

    [Fact]
    public void BuildPageOverlay_LongTranslation_IsReportedAsOverflowing()
    {
        // 一页装不下的译文必须被标出来（UI 据此提示用户），而不是画到页面外。
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody(
                    "p1-b0",
                    new string('测', 40000),
                    ScreenRect.FromBounds(72, 100, 200, 115))
            ]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)));

        Assert.Equal(["p1-b0"], overlay.OverflowingBlockIds);
        Assert.True(Assert.Single(overlay.Items).IsOverflowing);
    }

    [Fact]
    public void BuildPageOverlay_LongTranslation_FlowsDownInsteadOfShrinking()
    {
        // 1.8.0 的第一次实现把译文硬塞进原块的小矩形里，放不下就"整篇缩到 0.5 倍"，
        // 结果右页小到看不清。现在的约定是：**字号不低于 MinFontScale，
        // 放不下就顺着本栏往下排**——译文高度超过原块高度是预期行为。
        // 这里用一个 24pt 的短标题块配 200 字译文：1.0 倍时它必然排成多行。
        var block = DoneBody(
            "p1-b0",
            new string('测', 200),
            ScreenRect.FromBounds(20, 100, 280, 140),
            fontSize: 24);
        var page = new ScreenRect(0, 0, 300, 842);
        var layout = new DocumentLayout
        {
            Blocks = [block],
            Pages = [new DocumentPageInfo(1, page)]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, page),
            1.0);
        var item = Assert.Single(overlay.Items);

        // 单栏页的译文列宽现在取原文正文区（20–280），比整页窄，
        // 200 字 24pt 在这里会先轻微缩档再往下排，但不得缩到看不清。
        Assert.InRange(item.FontScale, 0.8, 1.0);
        Assert.False(item.IsOverflowing);
        // 排出来的高度超过原块高度，这是"往下排"而不是"缩小"的证据。
        Assert.True(
            item.Rect.Height > block.Rect.Height,
            $"译文高 {item.Rect.Height:F1}（宽 {item.Rect.Width:F1}，字号 {item.FontScale}）"
            + $" 未超过原块高 {block.Rect.Height:F1}，说明仍在硬塞");
        // 首段可以从正文区顶边（比首块高 TextGap 点）起排，因此允许这点偏差。
        Assert.True(
            item.Rect.Top >= block.Rect.Top - DocumentOverlayPolicy.TextGapPoints - 0.01,
            $"译文起点 {item.Rect.Top:F1} 跑到了原块 {block.Rect.Top:F1} 上方");
    }

    [Fact]
    public void BuildPageOverlay_CatastrophicallyTightBlock_ClampsInsteadOfShrinkingToNothing()
    {
        // 把一大段译文放进一页装不下的版面里：无论怎么缩都排不完。
        // 这时必须**停在可读下限并标出溢出**，而不是把字号缩到 0.2 倍糊弄过去。
        var block = DoneBody(
            "p1-b0",
            new string('测', 500),
            ScreenRect.FromBounds(72, 10, 200, 25));
        var page = new ScreenRect(0, 0, 595, 60);
        var layout = new DocumentLayout
        {
            Blocks = [block],
            Pages = [new DocumentPageInfo(1, page)]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, page),
            1.0);
        var item = Assert.Single(overlay.Items);

        Assert.True(item.FontScale >= DocumentOverlayPolicy.MinFontScale - 0.001);
        Assert.True(
            item.IsOverflowing,
            "装不下的块必须标成溢出，交给 UI 提示，而不是静默缩小");
    }

    [Fact]
    public void BuildPageOverlay_ManyBlocks_NeverOverlap()
    {
        // 顺栏排版的核心不变量：同栏译文按阅读顺序向下排，任意两段不重叠。
        var blocks = Enumerable.Range(0, 8)
            .Select(index => DoneBody(
                $"p1-b{index}",
                new string('测', 40 + (index * 10)),
                ScreenRect.FromBounds(72, 100 + (index * 30), 448, 115 + (index * 30)),
                index))
            .ToArray();
        var layout = new DocumentLayout { Blocks = blocks };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)));

        Assert.Equal(blocks.Length, overlay.Items.Count);
        var ordered = overlay.Items.OrderBy(item => item.Rect.Top).ToArray();
        for (var i = 1; i < ordered.Length; i++)
        {
            Assert.True(
                ordered[i].Rect.Top >= ordered[i - 1].Rect.Bottom - 0.01,
                $"第 {i} 段与上一段重叠：{ordered[i - 1].Rect.Bottom:F1} > {ordered[i].Rect.Top:F1}");
        }
    }

    [Fact]
    public void BuildPageOverlay_MasksCoverEveryTranslatedBlock()
    {
        // 遮盖必须覆盖每一个要回填译文的块，否则原文会从译文底下透出来（叠字）。
        var blocks = Enumerable.Range(0, 5)
            .Select(index => DoneBody(
                $"p1-b{index}",
                "译文内容",
                ScreenRect.FromBounds(72, 100 + (index * 40), 448, 130 + (index * 40)),
                index))
            .ToArray();
        var layout = new DocumentLayout { Blocks = blocks };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)));

        foreach (var item in overlay.Items)
        {
            var block = blocks.Single(b => b.Id == item.BlockId);
            var mask = Assert.Single(overlay.Masks, m => m.BlockId == item.BlockId);
            Assert.True(
                mask.Rect.Left <= block.Rect.Left &&
                mask.Rect.Top <= block.Rect.Top &&
                mask.Rect.Right >= block.Rect.Right &&
                mask.Rect.Bottom >= block.Rect.Bottom,
                $"{item.BlockId} 的遮盖没盖住原块");
        }
    }

    [Fact]
    public void BuildPageOverlay_UniformScaleBelowFloor_IsClampedToMinimum()
    {
        var layout = new DocumentLayout
        {
            Blocks = [DoneBody("p1-b0", "译文", ScreenRect.FromBounds(72, 100, 448, 115))]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)),
            uniformFontScale: 0);

        Assert.Equal(DocumentOverlayPolicy.MinFontScale, overlay.Items[0].FontScale, 3);
    }

    [Fact]
    public void BuildPageOverlay_ItemsFollowReadingOrder()
    {
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody("p1-b1", "后", ScreenRect.FromBounds(72, 200, 448, 215), 1),
                DoneBody("p1-b0", "先", ScreenRect.FromBounds(72, 100, 448, 115), 0)
            ]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842)));

        Assert.Equal(["p1-b0", "p1-b1"], overlay.Items.Select(item => item.BlockId));
        Assert.Equal(["p1-b0", "p1-b1"], overlay.Masks.Select(mask => mask.BlockId));
    }

    [Fact]
    public void BuildPageOverlay_PreserveBlock_PlacesEachBlockAtItsOriginalPosition()
    {
        var page = new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842));
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody("p1-b0", "第一段译文", ScreenRect.FromBounds(72, 100, 448, 140), 0),
                DoneBody("p1-b1", "第二段译文", ScreenRect.FromBounds(72, 200, 448, 240), 1)
            ],
            Pages = [page]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            page,
            1.0,
            DocumentOverlayLayoutMode.PreserveBlock);

        Assert.Equal(2, overlay.Items.Count);
        var first = overlay.Items.Single(item => item.BlockId == "p1-b0");
        var second = overlay.Items.Single(item => item.BlockId == "p1-b1");
        Assert.Equal(72, first.Rect.Left, 3);
        Assert.Equal(100, first.Rect.Top, 3);
        Assert.Equal(200, second.Rect.Top, 3);
        Assert.True(first.ClipToRect);
        Assert.True(second.ClipToRect);
        Assert.Empty(overlay.OverflowingBlockIds);
    }

    [Fact]
    public void BuildPageOverlay_PreserveBlock_DoesNotCrossIntoNextBlock()
    {
        var page = new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842));
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody("p1-b0", new string('测', 400), ScreenRect.FromBounds(72, 100, 448, 140), 0),
                DoneBody("p1-b1", "下一段", ScreenRect.FromBounds(72, 200, 448, 240), 1)
            ],
            Pages = [page]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            page,
            1.0,
            DocumentOverlayLayoutMode.PreserveBlock);

        var first = overlay.Items.Single(item => item.BlockId == "p1-b0");
        var second = overlay.Items.Single(item => item.BlockId == "p1-b1");
        Assert.True(
            first.Rect.Bottom <= second.Rect.Top - DocumentOverlayPolicy.TextGapPoints + 0.01,
            $"第一段底部 {first.Rect.Bottom:F1} 压到了第二段顶部 {second.Rect.Top:F1}");
    }

    [Fact]
    public void BuildPageOverlay_PreserveBlock_MarksOverflowWhenNoRoom()
    {
        var page = new DocumentPageInfo(1, new ScreenRect(0, 0, 300, 60));
        var layout = new DocumentLayout
        {
            Blocks = [DoneBody("p1-b0", new string('测', 2000), ScreenRect.FromBounds(72, 10, 200, 25))],
            Pages = [page]
        };

        var overlay = DocumentOverlayPolicy.BuildPageOverlay(
            layout,
            page,
            1.0,
            DocumentOverlayLayoutMode.PreserveBlock);

        var item = Assert.Single(overlay.Items);
        Assert.True(item.IsOverflowing);
        Assert.True(item.ClipToRect);
        Assert.Contains("p1-b0", overlay.OverflowingBlockIds);
    }

    // ── IsOverflowing / 容量估算 ────────────────────────────────────────

    [Fact]
    public void IsOverflowing_TranslationFitsTheBlock_IsFalse()
    {
        var block = DoneBody("p1-b0", "short", ScreenRect.FromBounds(72, 100, 448, 115));

        Assert.False(DocumentOverlayPolicy.IsOverflowing(block, "short", 1.0));
    }

    [Fact]
    public void IsOverflowing_EmptyGeometry_IsFalse()
    {
        var block = DoneBody("p1-b0", "x", ScreenRect.Empty);

        Assert.False(DocumentOverlayPolicy.IsOverflowing(block, new string('x', 500), 1.0));
    }

    [Fact]
    public void IsOverflowing_SmallerFontScale_NeverIncreasesOverflow()
    {
        var block = DoneBody(
            "p1-b0",
            new string('测', 100),
            ScreenRect.FromBounds(72, 100, 200, 200));

        var tight = DocumentOverlayPolicy.IsOverflowing(block, block.Translation!, 1.0);
        var loose = DocumentOverlayPolicy.IsOverflowing(block, block.Translation!, 0.6);

        Assert.True(tight);
        Assert.False(loose);
    }

    [Fact]
    public void EstimateCapacity_ZeroFontSize_ReturnsZero() =>
        Assert.Equal(
            0,
            DocumentOverlayPolicy.EstimateCapacity(
                ScreenRect.FromBounds(0, 0, 400, 100),
                0));

    [Fact]
    public void EstimateCapacity_TallerRect_HoldsMoreCharacters()
    {
        var single = DocumentOverlayPolicy.EstimateCapacity(
            ScreenRect.FromBounds(0, 0, 400, 14.5),
            10);
        var triple = DocumentOverlayPolicy.EstimateCapacity(
            ScreenRect.FromBounds(0, 0, 400, 43.5),
            10);

        Assert.True(triple > single);
    }

    [Fact]
    public void EstimateTextWidth_CjkWiderThanLatin_AndWhitespaceNarrowest()
    {
        var latin = DocumentOverlayPolicy.EstimateTextWidth("abcd", 10);
        var cjk = DocumentOverlayPolicy.EstimateTextWidth("中文中文", 10);
        var spaces = DocumentOverlayPolicy.EstimateTextWidth("    ", 10);

        Assert.True(cjk > latin);
        Assert.True(spaces < latin);
    }

    // ── ComputeUniformFontScale ────────────────────────────────────────

    [Fact]
    public void ComputeUniformFontScale_NoCoveredBlocks_ReturnsOne()
    {
        var layout = new DocumentLayout
        {
            Blocks =
            [
                Block(
                    "p1-b0",
                    DocumentBlockKind.Table,
                    DocumentBlockStatus.Skipped,
                    null,
                    ScreenRect.FromBounds(72, 100, 448, 300))
            ]
        };

        Assert.Equal(1.0, DocumentOverlayPolicy.ComputeUniformFontScale(layout));
    }

    [Fact]
    public void ComputeUniformFontScale_AllTranslationsFit_ReturnsOne()
    {
        var layout = new DocumentLayout
        {
            Blocks = [DoneBody("p1-b0", "短", ScreenRect.FromBounds(72, 100, 448, 115))]
        };

        Assert.Equal(1.0, DocumentOverlayPolicy.ComputeUniformFontScale(layout));
    }

    [Fact]
    public void ComputeUniformFontScale_LongTranslationThatStillFits_StaysAtFullSize()
    {
        // 500 字的译文在一页里以 1.0 倍排得下（按原块宽度的 1.6 倍折行，约占 450pt），
        // 因此**不应该**缩小。旧实现按"块自身的 15pt 高"判断，会把它判成溢出并把全篇缩到下限。
        var layout = new DocumentLayout
        {
            Blocks =
            [
                DoneBody(
                    "p1-b0",
                    new string('测', 500),
                    ScreenRect.FromBounds(72, 100, 448, 115))
            ],
            Pages = [new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842))]
        };

        Assert.Equal(1.0, DocumentOverlayPolicy.ComputeUniformFontScale(layout));
    }

    [Fact]
    public void ComputeUniformFontScale_NeverGoesBelowReadableFloor()
    {
        // 20 个块 × 4000 字：连"顺栏往下排"也吃不消（4040 字 × 24pt 行高 × 20 块），
        // 此时**停在可读下限**，由 UI 标出溢出，而不是缩成 0.1 倍的小字（旧实现的行为）。
        var blocks = new List<DocumentBlock>();
        for (var i = 0; i < 20; i++)
        {
            blocks.Add(DoneBody(
                $"p1-b{i}",
                new string('测', 4000),
                ScreenRect.FromBounds(72, 100 + (i * 20), 448, 115 + (i * 20)),
                i));
        }

        var layout = new DocumentLayout { Blocks = blocks };
        var scale = DocumentOverlayPolicy.ComputeUniformFontScale(layout);

        Assert.Equal(DocumentOverlayPolicy.MinFontScale, scale);
        Assert.True(
            scale >= 0.6,
            $"缩放档 {scale} 已经低到看不清了，应当保底在可读区间");
    }

    [Fact]
    public void ComputeUniformFontScale_LayoutWithoutPageRecords_StillScales()
    {
        // 只有块、没有 Pages 记录时也必须真的算出缩放档。旧实现在这种情况下
        // 循环空转、静默返回 1.0，看起来"没缩放"，实际是没算。
        var blocks = new List<DocumentBlock>();
        for (var i = 0; i < 20; i++)
        {
            blocks.Add(DoneBody(
                $"p1-b{i}",
                new string('测', 4000),
                ScreenRect.FromBounds(72, 100 + (i * 20), 448, 115 + (i * 20)),
                i));
        }

        var layout = new DocumentLayout { Blocks = blocks };
        var scale = DocumentOverlayPolicy.ComputeUniformFontScale(layout);

        Assert.Equal(DocumentOverlayPolicy.MinFontScale, scale);
        Assert.True(
            scale >= 0.6,
            $"缩放档 {scale} 已经低到看不清了，应当保底在可读区间");
    }

    [Fact]
    public void ComputeUniformFontScale_OneHugeBlock_DoesNotShrinkTheWholeDocument()
    {
        // 10 个块里 9 个很小、1 个极大：通过率规则要求 90% 的页放得下，
        // 单页放不下就缩到可读下限，但**不能低于下限**。
        var blocks = new List<DocumentBlock>();
        for (var i = 0; i < 9; i++)
        {
            blocks.Add(DoneBody(
                $"p1-b{i}",
                "短",
                ScreenRect.FromBounds(72, 100 + (i * 20), 448, 115 + (i * 20)),
                i));
        }

        blocks.Add(DoneBody(
            "p1-b9",
            new string('测', 100000),
            ScreenRect.FromBounds(72, 280, 448, 295),
            9));

        var layout = new DocumentLayout
        {
            Blocks = blocks,
            Pages = [new DocumentPageInfo(1, new ScreenRect(0, 0, 595, 842))]
        };

        var scale = DocumentOverlayPolicy.ComputeUniformFontScale(layout);

        Assert.Equal(DocumentOverlayPolicy.MinFontScale, scale);
    }

    // ── ConstrainMask ──────────────────────────────────────────────────

    [Fact]
    public void ConstrainMask_NoProtectedRegion_ReturnsMaskUnchanged()
    {
        var mask = ScreenRect.FromBounds(72, 100, 448, 115);

        Assert.Equal(mask, DocumentOverlayPolicy.ConstrainMask(mask, []));
    }

    [Fact]
    public void ConstrainMask_MostlyOverlappingProtectedRegion_ReturnsEmpty()
    {
        var mask = ScreenRect.FromBounds(72, 100, 448, 300);
        ScreenRect[] protectedRegions = [ScreenRect.FromBounds(60, 90, 460, 310)];

        Assert.True(DocumentOverlayPolicy.ConstrainMask(mask, protectedRegions).IsEmpty);
    }

    [Fact]
    public void ConstrainMask_MinorOverlap_ShrinksToTheRightOfTheRegion()
    {
        // 图块只压住遮盖矩形左边 20 点（< 50%）：遮盖收缩到图块右侧之外。
        var mask = ScreenRect.FromBounds(72, 100, 448, 115);
        ScreenRect[] protectedRegions = [ScreenRect.FromBounds(40, 90, 92, 125)];

        var result = DocumentOverlayPolicy.ConstrainMask(mask, protectedRegions);

        Assert.False(result.IsEmpty);
        Assert.Equal(92 + DocumentOverlayPolicy.MaskKeepOutPoints, result.Left, 3);
        Assert.Equal(448, result.Right, 3);
        Assert.Equal(100, result.Top, 3);
        Assert.Equal(115, result.Bottom, 3);
    }

    [Fact]
    public void ConstrainMask_ShrinkConsumesWholeMask_ReturnsEmpty()
    {
        // 保留区域右边界 + 2 点已经越过遮盖矩形右边界：结果必须是空矩形，
        // 调用方据此跳过这个块，而不是画出一个负宽度的矩形。
        var mask = ScreenRect.FromBounds(72, 100, 100, 115);
        ScreenRect[] protectedRegions = [ScreenRect.FromBounds(40, 90, 99, 125)];

        var constrained = DocumentOverlayPolicy.ConstrainMask(mask, protectedRegions);

        Assert.True(constrained.IsEmpty);
        Assert.Equal(0, constrained.Width);
        Assert.Equal(0, constrained.Height);
    }

    [Fact]
    public void ConstrainMask_TwoOverlappingRegions_ShrinksTwiceWithoutInverting()
    {
        var mask = ScreenRect.FromBounds(72, 100, 448, 115);
        ScreenRect[] protectedRegions =
        [
            ScreenRect.FromBounds(40, 90, 100, 125),
            ScreenRect.FromBounds(40, 90, 250, 125)
        ];

        var result = DocumentOverlayPolicy.ConstrainMask(mask, protectedRegions);

        Assert.False(result.IsEmpty);
        Assert.True(result.Right >= result.Left);
        Assert.True(result.Bottom >= result.Top);
        Assert.Equal(250 + DocumentOverlayPolicy.MaskKeepOutPoints, result.Left, 3);
        Assert.Equal(448, result.Right, 3);
    }

    [Fact]
    public void ConstrainMask_LaterRegionSwallowsTheShrunkMask_ReturnsEmpty()
    {
        // 先按窄图块收缩，随后又遇到一个几乎覆盖整条遮盖的保留区域：必须返回空矩形。
        var mask = ScreenRect.FromBounds(72, 100, 448, 115);
        ScreenRect[] protectedRegions =
        [
            ScreenRect.FromBounds(40, 90, 100, 125),
            ScreenRect.FromBounds(40, 90, 440, 125)
        ];

        var result = DocumentOverlayPolicy.ConstrainMask(mask, protectedRegions);

        Assert.True(result.IsEmpty);
    }

    [Fact]
    public void ConstrainMask_EmptyProtectedList_KeepsMask() =>
        Assert.False(DocumentOverlayPolicy.ConstrainMask(
            ScreenRect.FromBounds(72, 100, 448, 115),
            []).IsEmpty);

    // ── 行内公式还原（公式只搬运，不翻译） ────────────────────────────

    [Fact]
    public void RestoreInlineSpans_ReplacesDollarSegmentsWithOriginalGlyphs()
    {
        DocumentTextSpan[] spans =
        [
            new("T1", new ScreenRect(10, 10, 20, 20), DocumentSpanKind.InlineFormula)
        ];

        Assert.Equal(
            "温度为 T1 时读数稳定。",
            DocumentOverlayPolicy.RestoreInlineSpans(
                "温度为 $T_1$ 时读数稳定。",
                spans));
    }

    [Fact]
    public void RestoreInlineSpans_UsesSpansInOrder()
    {
        DocumentTextSpan[] spans =
        [
            new("QND", new ScreenRect(0, 0, 10, 10), DocumentSpanKind.InlineFormula),
            new("99.63%", new ScreenRect(0, 0, 10, 10), DocumentSpanKind.InlineFormula)
        ];

        Assert.Equal(
            "保真度 QND 为 99.63% 。",
            DocumentOverlayPolicy.RestoreInlineSpans(
                "保真度 $QND$ 为 $99.63\\%$ 。",
                spans));
    }

    [Fact]
    public void RestoreInlineSpans_UnpairedDollar_IsLeftUnchanged() =>
        Assert.Equal(
            "价格 $5",
            DocumentOverlayPolicy.RestoreInlineSpans(
                "价格 $5",
                [new DocumentTextSpan("x", ScreenRect.Empty, DocumentSpanKind.InlineFormula)]));

    [Fact]
    public void RestoreInlineSpans_NoFormulas_ReturnsTranslationUnchanged() =>
        Assert.Equal(
            "$plain$",
            DocumentOverlayPolicy.RestoreInlineSpans(
                "$plain$",
                []));
}
