using LightTranslate.Core.Documents;
using LightTranslate.Core.Reading;

namespace LightTranslate.Infrastructure.Reading;

/// <summary>原件校验通过后再换版。用同页、同文和位置共同确认来源，拒绝按新旧段号硬贴译文。</summary>
public static class PdfStudyUpgrade
{
    public static bool Needed(ReadingSnapshot doc) => !doc.IsExample && doc.Layout.Kind==DocumentKind.Pdf &&
        doc.Layout.LayoutRevision < DocumentLayout.PaperRevision && doc.SourceDigest.Length > 0 &&
        (doc.Layout.LayoutRevision < 3 || doc.Layout.Blocks.Any(b =>
            b.Kind == DocumentBlockKind.Body && DisplayEquationPolicy.MayContainEquation(b.Text) ||
            b.Kind == DocumentBlockKind.Formula && DisplayEquationPolicy.IsProseWithMeasurement(b.Text)));

    public static StudyData Reconcile(StudyData previous, DocumentLayout parsed)
    {
        if (previous.Paper is not { } prior || !Needed(prior) || parsed.Kind!=DocumentKind.Pdf ||
            parsed.LayoutRevision!=DocumentLayout.PaperRevision || prior.Layout.PageCount!=parsed.PageCount ||
            parsed.Blocks.Count==0 || parsed.Pages.Where((p,i)=>Math.Abs(prior.Layout.Pages[i].Width-p.Width)>1 ||
                Math.Abs(prior.Layout.Pages[i].Height-p.Height)>1 || prior.Layout.Pages[i].HasTextLayer && !p.HasTextLayer).Any())
            return previous;

        var old = prior.Layout.Blocks;
        var visible = ReadingGuide.VisibleBlocks(parsed);
        var byPage = visible.ToLookup(b=>b.PageNumber);
        if(ReadingGuide.VisibleBlocks(prior.Layout).Any(b=>!byPage.Contains(b.PageNumber))) return previous;
        var formulaUpgrade = prior.Layout.LayoutRevision == 3;
        if (formulaUpgrade && old.Count == parsed.Blocks.Count && old.Zip(parsed.Blocks)
            .All(p => p.First.Text == p.Second.Text && p.First.Kind == p.Second.Kind &&
                p.First.PageNumber == p.Second.PageNumber && p.First.Rect == p.Second.Rect))
        {
            return previous with
            {
                Paper = prior with
                {
                    Layout = prior.Layout with { LayoutRevision = DocumentLayout.PaperRevision }
                }
            };
        }
        var oldIds = old.Select(b=>b.Id).ToHashSet();
        var notes = prior.Notes.ToDictionary(n=>n.BlockId);
        var revised = prior.Revised.ToHashSet();
        var flags = prior.Flagged.ToHashSet();
        var archive = prior.Previous.ToList();
        var preserved = new Dictionary<string,DocumentBlock>();
        var byText = visible.ToLookup(b=>(b.PageNumber,b.Text.Trim()));
        foreach(var b in old.OrderByDescending(x=>notes.ContainsKey(x.Id)||revised.Contains(x.Id)||previous.Drafts.ContainsKey(x.Id))
            .ThenByDescending(x=>!string.IsNullOrEmpty(x.Translation)))
        {
            var peers=byText[(b.PageNumber,b.Text.Trim())].Where(p=>!preserved.ContainsKey(p.Id) &&
                (!string.IsNullOrWhiteSpace(b.Text) || p.Kind==b.Kind) &&
                (b.Rect.IsEmpty || p.Rect.IsEmpty || b.Rect.OverlapRatio(p.Rect)>.70 &&
                Math.Min(b.Rect.Area,p.Rect.Area)>.53*Math.Max(b.Rect.Area,p.Rect.Area))).Take(2).ToArray();
            if (peers.Length==1 && (string.IsNullOrWhiteSpace(b.Translation) || ReadingGuide.CanTranslate(peers[0])))
                preserved.Add(peers[0].Id,b);
        }

        var retained = preserved.Values.Select(b=>b.Id).ToHashSet();
        var keptNotes = new List<ReadingNote>();
        foreach(var b in old)
        {
            var note=notes.GetValueOrDefault(b.Id);
            var draft=previous.Drafts.GetValueOrDefault(b.Id)??"";
            var broken = note?.RelatedBlockId is { Length:>0 } paired && !retained.Contains(paired);
            if (retained.Contains(b.Id) && note!=null)
                keptNotes.Add(broken ? note with { RelatedBlockId="" } : note);
            if (retained.Contains(b.Id) && !broken) continue;
            if (!string.IsNullOrWhiteSpace(b.Translation) || note!=null || draft.Length>0 || revised.Contains(b.Id) || flags.Contains(b.Id))
                archive.Add(new(b.PageNumber,b.Id,b.Text,b.Translation??"",note,draft,revised.Contains(b.Id),flags.Contains(b.Id)));
        }
        var occupied = new HashSet<string>(oldIds);
        var blocks = new List<DocumentBlock>(parsed.Blocks.Count);
        foreach(var block in parsed.Blocks)
        {
            if(preserved.TryGetValue(block.Id,out var before))
            {
                var update=block with {Id=before.Id};
                if (!string.IsNullOrWhiteSpace(before.Translation))
                    update=update with {Status=DocumentBlockStatus.Done, Translation=before.Translation, Direction=before.Direction};
                blocks.Add(update);
                continue;
            }
            // 被拆分的旧段号不能指向恰好排在同一序号的另一段。旧研究笔记的跳转宁缺勿错。
            var id=block.Id;
            while(!occupied.Add(id)) id+="-r";
            blocks.Add(block with {Id=id});
        }
        var layout=ReadingGuide.EnsureReadablePages(parsed with {Blocks=blocks});
        var current=old.FirstOrDefault(b=>b.Id==prior.CurrentBlockId);
        var target=retained.Contains(prior.CurrentBlockId)?prior.CurrentBlockId:
            ReadingGuide.VisibleBlocks(layout).FirstOrDefault(b=>b.PageNumber==(current?.PageNumber??1))?.Id??"";
        var snapshot=prior with
        {
            Layout = layout,
            CurrentBlockId = target,
            ViewportBlockId = formulaUpgrade && retained.Contains(prior.ViewportBlockId) ? prior.ViewportBlockId : target,
            ViewportFraction = formulaUpgrade && retained.Contains(prior.ViewportBlockId) ? prior.ViewportFraction : 0,
            Appearance = formulaUpgrade ? prior.Appearance :
                prior.Appearance with { PdfMargins = true, ActiveMargin = null, PdfPosition = null },
            PinnedBlockId=retained.Contains(prior.PinnedBlockId)?prior.PinnedBlockId:"",
            Notes=keptNotes, Previous=archive.ToArray(), Revised=prior.Revised.Where(retained.Contains).ToArray(),
            Flagged=prior.Flagged.Where(retained.Contains).ToArray(),
            MarginPositions=prior.MarginPositions.Where(p=>retained.Contains(p.Key)||p.Key.StartsWith("area-",StringComparison.Ordinal)).ToDictionary()
        };
        if(!ReadingFile.IsValid(snapshot)) return previous;
        return previous with {Paper=snapshot,Drafts=previous.Drafts.Where(pair=>retained.Contains(pair.Key)).ToDictionary()};
    }
}
