using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LightTranslate.Core.Documents;
using LightTranslate.Core.Geometry;
using LightTranslate.Core.Reading;
using LightTranslate.Core.Selection;
using LightTranslate.Infrastructure.Documents;
using LightTranslate.Infrastructure.Reading;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private bool _marginMode;
    private bool _marginNav;
    private bool _marginSelecting;
    private bool _dismissed;
    private bool _fromMargins;
    private string? _regionKey;
    private MarginPassage? _pendingArea;
    private Dictionary<string,double> _marginPositions = [];
    private Dictionary<string,bool> _leftMargins = [];
    private HashSet<string> _expandedMargins = [];
    private MarginSides _sides;
    private PageAnnotation? SelectedRegion => _marginMode && _regionKey != null ?
        PageNotes.Annotations.FirstOrDefault(a=>a.IsMargin && AreaKey(a.Id)==_regionKey) : null;
    private static string AreaKey(Guid id)=>"area-"+id.ToString("N");
    private ReadingAppearance SavedAppearance()
    {
        // 临时找不到文件时，退回段落模式不能覆盖上次的页码、缩放和选区。
        if (!_pdfAvailable && _snapshot is { Layout.Kind: DocumentKind.Pdf } missing)
            return _appearance with
            {
                PdfMargins = missing.Appearance.PdfMargins, ActiveMargin = missing.Appearance.ActiveMargin,
                MarginSides = _sides, PdfPosition = missing.Appearance.PdfPosition
            };
        return _appearance with
        {
            PdfMargins = _marginMode, ActiveMargin = SelectedRegion?.Id, MarginSides = _sides,
            PdfPosition = _marginMode ? Margins.CapturePosition() : null
        };
    }
    private string _marginStream="";
    private string _marginError="";

    private void ConnectMargins()
    {
        Margins.Requested+=MarginRequest;
        Margins.TextAction+=PaperTextAction;
        Margins.PositionChanged+=()=>
        {
            if (_marginMode && !_loading && !_sync && !_closing) PlanSave(false);
        };
        Margins.LanesChanged+=sides=>
        {
            _sides=sides; PlanSave(false); DrawMarginPage(false);
        };
        Margins.FixedChanged+=id=>
        {
            if(!_expandedMargins.Add(id))_expandedMargins.Remove(id);
            if(_pendingArea?.Key!=id) SetDirty();
            DrawMarginPage(false);
        };
        Margins.Chosen+=MarginChosen;
        Margins.Circled+=async (page,rect)=>await CircleAsync(page,rect);
        Margins.PictureRequested+=async (page,rect)=>await PictureNoteAsync(page,rect,AnnotationKind.Area,"");
        Margins.PageRequested+=MarginPage;
        Margins.Translated.FormulaCopyRequested+=CopyFormula;
        Margins.Moved+=(id,value,left)=>
        {
            if(value==null && left==null) { _marginPositions.Remove(id); _leftMargins.Remove(id); }
            if(value!=null) _marginPositions[id]=value.Value;
            if(left!=null) _leftMargins[id]=left.Value;
            if(left!=null && _sides is MarginSides.Left or MarginSides.Right)
            {
                if(Margins.ActualWidth>=1134)
                {
                    foreach(var key in Margins.PlacedKeys.Where(k=>k!=id))
                        _leftMargins[key]=_sides==MarginSides.Left;
                    _sides=MarginSides.Both;
                }
                else _sides=left==true ? MarginSides.Left : MarginSides.Right;
            }
            if (_pendingArea?.Key != id) SetDirty();
            DrawMarginPage(false);
        };
        Margins.Changed+=MarginChanged;
        ConnectMarginMarkup();
    }

    private void MarginChanged(string field,string text)
    {
        if(!_marginMode || _sync || Current is not { } row) return;
        if(field=="Region" && _pendingArea is { } region)
        {
            _areaEdited=true;
            _pendingArea=region with { Source=text, Warning="" };
            return;
        }
        if(field!="Comment") return;
        if(SelectedRegion is { } note)
        {
            if (note.Comment!=text) PageNotes.SaveMargin(note with { Comment=text });
        }
        else if (_pendingArea is { DraftImage:{ } draft } pending && text.Length>0)
        {
            SaveImage(pending,draft with { Comment=text });
            DrawMarginPage(false);
        }
        else if (_regionKey==null && row.Note?.Comment!=text && (row.Note!=null || text.Length>0))
        {
            var existing=row.Note ?? new ReadingNote(row.Block.Id,ReadingNote.Categories[0],"");
            row.SetNote(existing with {Comment=text});
            SetDirty();
            RefreshCounts();
            if (_filter == ReadingFilter.Notes || _searchText.Length>0) RefreshLinks();
        }
    }

    private void ResetMargins(ReadingSnapshot snapshot)
    {
        _marginMode = _pdfAvailable && snapshot.Layout.Kind==DocumentKind.Pdf && snapshot.Appearance.PdfMargins;
        _marginPositions = snapshot.MarginPositions.ToDictionary();
        _leftMargins = snapshot.LeftMargins.ToDictionary();
        _expandedMargins = snapshot.ExpandedMargins.ToHashSet();
        _sides = snapshot.Appearance.MarginSides;
        _regionKey = _marginMode && snapshot.Appearance.ActiveMargin is { } selected &&
            snapshot.Annotations.Any(a=>a.IsMargin && a.Id==selected) ? AreaKey(selected) : null;
        _marginNav=_dismissed=_fromMargins=false;
        _pendingArea=null; _marginError=_marginStream="";
        _corrections.Clear();
        _areaEdited=false;
        UpdateCorrectionButton();
        Margins.Reset();
        MarginView.Visibility = Show(snapshot.Layout.Kind == DocumentKind.Pdf);
    }

    private void Margin_Click(object sender, RoutedEventArgs e) => ToggleMargins();

    private async void ToggleMargins()
    {
        if (Busy || _snapshot?.Layout.Kind != DocumentKind.Pdf) return;
        if (_pdfAvailable) SetMargins(!_marginMode);
        else await PickOriginalAsync(openMargins: true);
    }

    internal void SetMargins(bool enabled)
    {
        if(Busy || !_pdfAvailable || _snapshot?.Layout.Kind!=DocumentKind.Pdf)return;
        var note = enabled && _writing && PageNotes.Active is { IsMargin:true } ? PageNotes.Active : null;
        if (_writing) { PageNotes.EndCrop(); PagePreview.SetWriting(false); }
        if (_pendingArea!=null) ClearRegion();
        _marginMode=enabled;
        _writing=_peek=_focus=_originalOnly=_dismissed=_fromMargins=false;
        _regionKey=note==null?null:AreaKey(note.Id);
        _marginError="";
        HideReference();
        SelectionBar.Visibility=Visibility.Collapsed;
        _selection="";
        if (note!=null) SelectOwner(note.Page,note.Bounds);
        ApplyPanels();
        if (enabled)
        {
            DrawMarginPage(true);
            Notify("单击看段，三击选整段。空白处拖框截图，Alt 拖框圈译。");
        }
        else
        {
            RefreshSelected();
            if(Current!=null) Reveal(Current);
            Notify("已回到段落阅读。Ctrl+Shift+T 返回页边译注。");
        }
        PlanSave(false);
    }

    private void DrawMarginPage(bool reveal)
    {
        if (!_marginMode || _sync || _closing || _snapshot is not { } book || Current is not { } current || !_pdfAvailable) return;
        var page = current.Block.PageNumber;
        var rows = _rows.Where(r=>r.Block.PageNumber==page && !r.Block.Rect.IsEmpty).ToArray();
        var active = _dismissed ? null : _regionKey ?? current.Block.Id;
        var items = new List<MarginPassage>();
        foreach (var row in rows)
        {
            var block=row.Block;
            if (active!=block.Id && !_expandedMargins.Contains(block.Id) && !row.HasTranslation && row.Note==null) continue;
            var visual=block.Kind is DocumentBlockKind.Table or DocumentBlockKind.Figure or DocumentBlockKind.Formula;
            var message=row.HasProblem ? "有数字、术语或限定条件待核对。" : "";
            if(!string.IsNullOrEmpty(block.FailureMessage))message="上次翻译未完成，可重试。";
            if(block.Status==DocumentBlockStatus.Translating)message=_retryNote.Length>0?_retryNote:"正在翻译…";
            if (visual && block.SkipReason==ReadingGuide.PageImageReason) message="此页没有可用的文字层，可在原页框选做笔记。";
            var source=block.Text;
            if(visual && source.Length==0)
                source= _rows.FirstOrDefault(r=>r.Block.PageNumber==page &&
                    r.Block.Kind is DocumentBlockKind.FigureCaption or DocumentBlockKind.TableCaption &&
                    RelatedIllustration(r)==row)?.Source ?? "";
            items.Add(new(block.Id,page,block.Rect,row.Label,source,row.DisplayTranslation,row.Note?.Comment??"",
                row.CanTranslate && !HasDraft(row), false, row.Note != null, message, visual, Markup: row.Note?.Markup));
        }
        foreach(var crop in PageNotes.Annotations.Where(a=>a.Page==page&&a.IsMargin))
        {
            var key=AreaKey(crop.Id);
            items.Add(new(key,page,crop.Bounds,crop.DisplayLabel,crop.Quote,
                key==active && _marginStream.Length>0 ? _marginStream : crop.MarginTranslation,crop.Comment,
                crop.Quote.Length>0,true,true,key==active?_marginError:"",
                Picture:crop.Kind is AnnotationKind.Figure or AnnotationKind.Table or AnnotationKind.Equation ||
                    crop.Quote.Length == 0 || crop.Label == "截图笔记" ? crop.Image : null, TextLines: crop.TextLines, Markup: crop.Markup));
        }
        if (_pendingArea is { } choice && choice.Page==page && choice.Key==active)
            items.Add(choice with {Target=_marginStream, Warning=_marginError.Length==0?choice.Warning:_marginError});
        var entries=items.OrderBy(i=>i.Bounds.Top).ThenBy(i=>i.Bounds.Left).ToArray();
        var link = active==current.Block.Id ?
            _connections.From(active).FirstOrDefault() ?? _connections.To(active).FirstOrDefault() : null;
        Margins.ReferenceLink.Content=link==null ? "" : link.Label.StartsWith("提及 ",StringComparison.Ordinal)
            ? "查看引用处　R" : $"查看 {link.Label}　R";
        Margins.ReferenceLink.Visibility=Show(link!=null);
        Margins.SetBusy(Busy,LocalOnly);
        Margins.Display(_services.Renderer,book.Layout,page,rows.Select(r=>r.Block).ToArray(),entries,active,
            _marginPositions,_leftMargins,_expandedMargins,_sides,reveal,Library!=null);
        ReadPosition.Text=$"第 {page} / {book.Layout.PageCount} 页";
        Prev.IsEnabled=page>1;Next.IsEnabled=page<book.Layout.PageCount;
    }

    private void SelectOwner(int page,ScreenRect rect)
    {
        var owner=_rows.Where(r=>r.Anchor.Page==page).OrderByDescending(r=>r.Block.Rect.OverlapRatio(rect))
            .ThenBy(r=>Math.Abs(r.Block.Rect.CenterY-rect.CenterY)).FirstOrDefault();
        if(owner==null)return;
        _marginSelecting=true;
        try{Paragraphs.SelectedItem=owner;}
        finally{_marginSelecting=false;}
    }

    internal void MarginPage(int page)
    {
        if ((Busy && !(Margins.FollowingScroll && _translating && _regionKey==null)) || !_marginMode || _snapshot==null) return;
        page=Math.Clamp(page,1,_snapshot.Layout.PageCount);
        var target = _rows.FirstOrDefault(row=>row.Block.PageNumber==page);
        if(target==null)return;
        ClearRegion();
        if (Margins.FollowingScroll)
        {
            // 阅读经过的页面不写入跳转历史，也不自动打开/翻译第一段。
            _marginSelecting=true;
            _dismissed=true;
            try { Paragraphs.SelectedItem=target; }
            finally { _marginSelecting=false; }
            return;
        }
        Jump(target);
        DrawMarginPage(false);
        Margins.ScrollToCurrent();
    }

    private void ClearRegion(bool rotating=false)
    {
        if(_pendingArea!=null)
        {
            SetAside(_pendingArea,rotating);
            _marginPositions.Remove(_pendingArea.Key);
            _leftMargins.Remove(_pendingArea.Key);
            _expandedMargins.Remove(_pendingArea.Key);
        }
        _pendingArea=null; _regionKey=null; _areaEdited=false;
        _marginStream=_marginError=""; _dismissed=false;
    }

    private async void MarginChosen(string id)
    {
        if(!_marginMode || Busy || _closing)return;
        if(_pendingArea?.Key==id)return;
        if(_snapshot==null)return;
        ClearRegion();
        if(_byId.TryGetValue(id,out var row))
        {
            Paragraphs.SelectedItem=row;
            DrawMarginPage(false);
            PlanSave(false);
            if (Margins.Selected is { Graphic:true } graphic && row.Block.SkipReason!=ReadingGuide.PageImageReason)
            {
                await PictureNoteAsync(graphic.Page,graphic.Bounds,PageAnnotationPolicy.KindOf(row.Block.Kind),graphic.Source);
                return;
            }
            if(Margins.SendOnSelection && row.CanTranslate && !row.HasTranslation && !HasDraft(row))
            {
                if(QuickSelection.IsSensitive(row.Block.Text)) Notify("这一段可能含敏感内容，未自动发送。",true);
                else await TranslateAsync("Single");
            }
        }
        else if(PageNotes.Annotations.FirstOrDefault(a=>a.IsMargin&&AreaKey(a.Id)==id) is { } note)
        {
            _regionKey=id;
            SelectOwner(note.Page,note.Bounds);
            DrawMarginPage(true);
            PlanSave(false);
        }
    }

    private async Task PictureNoteAsync(int page,ScreenRect rect,AnnotationKind kind,string quote)
    {
        if (Busy || !_marginMode || !_pdfAvailable || _snapshot is not { } book || page!=Margins.CurrentPage) return;
        var note=PageNotes.Annotations.FirstOrDefault(a=>a.IsMargin && a.Page==page && a.Kind==kind &&
            SameRegion(a.Bounds,rect) && (kind!=AnnotationKind.Area || a.Label=="截图笔记"));
        var saved=note!=null;
        if (!saved)
        {
            await FileOperation("正在本机截取原图…",async token=>
            {
                if(!await HasMatchingPdfAsync(book,token)) throw new InvalidDataException("原件已变化，请重新关联 PDF。");
                var clip=await new PdfAnnotationService(_services.Renderer)
                    .CaptureAsync(book.Layout,page,rect,kind,quote,token);
                token.ThrowIfCancellationRequested();
                if (_closing || _snapshot!=book || !_marginMode || Margins.CurrentPage!=page) return;
                note=clip with { IsMargin=true, Label=kind==AnnotationKind.Area ? "截图笔记" : clip.Label+"笔记" };
            });
        }
        if (note==null || _closing || _snapshot!=book || !_marginMode || Margins.CurrentPage!=page) return;
        ClearRegion();
        _regionKey=AreaKey(note.Id);
        if (!saved) _pendingArea=new(_regionKey,page,rect,note.Label,note.Quote,"","",false,true,false,
            Picture:note.Image,DraftImage:note);
        SelectOwner(page,rect);
        DrawMarginPage(false);
        FocusComment();
        Notify(saved ? "已打开这张图的笔记。" : "输入笔记后保留原图和页码。不输入直接点别处即可取消。");
    }

    private void FocusComment()
    {
        if (!Margins.Comment.IsVisible) return;
        Margins.Comment.Focus();
        Margins.Comment.CaretIndex=Margins.Comment.Text.Length;
        Margins.Comment.BringIntoView();
    }

    internal async Task CircleAsync(int page,ScreenRect rect)
    {
        if(!_marginMode || Busy || _snapshot is not { } book || !_pdfAvailable || page!=Margins.CurrentPage)return;
        if (_pendingArea is { } pending && pending.Page==page && SameRegion(pending.Bounds,rect)) return;
        var parked=_corrections.FindLastIndex(c=>c.Area.Page==page && SameRegion(c.Area.Bounds,rect));
        if (parked>=0) { RestoreCorrection(parked); return; }
        var existing = PageNotes.Annotations.FirstOrDefault(a=>a.IsMargin && a.Page==page && SameRegion(a.Bounds,rect));
        if(existing!=null){ MarginChosen(AreaKey(existing.Id)); return; }
        ClearRegion();
        var key=AreaKey(Guid.NewGuid());
        await FileOperation("正在本机读取选区…",async token=>
        {
            if(!await HasMatchingPdfAsync(book,token))
            { Notify("PDF 原件已变化，不能从其他版本提取文字。",true); return; }
            var text=await PdfLayoutExtractor.SelectedTextAsync(book.Layout,page,rect,token);
            token.ThrowIfCancellationRequested();
            if(_closing || !_marginMode || _snapshot!=book || Margins.CurrentPage!=page) return;
            SelectOwner(page,rect);
            var warning=text.Length==0?"未读到文字。可手工输入，或点“写笔记”保存原图。":
                text.Length>8000?"选区超过 8000 个字符，请缩小选区或自行精简后再译。":"";
            _regionKey=key;
            _pendingArea=new(key,page,rect,"圈选译注",text,"","",true,true,false,warning);
        });
        if(_regionKey!=key || _pendingArea==null)return;
        DrawMarginPage(false);
        if(Margins.SendOnSelection && _pendingArea.Source.Length is >0 and <=8000)
            await TranslateAreaAsync();
        else Notify("已在本机读取选区。可校正原文后翻译，或只保留框选笔记。");
    }

    private string PendingSource() => (_pendingArea?.Source ?? SelectedRegion?.Quote ?? "").Trim();

    private async Task<PageAnnotation?> RetainCircleAsync(string? translation,CancellationToken token)
    {
        if(SelectedRegion is { } former)
        {
            if(translation==null)return former;
            var revised=former with {MarginTranslation=translation};
            PageNotes.SaveMargin(revised);
            return revised;
        }
        if(_pendingArea is not { } region || _snapshot is not { } doc || region.Key!=_regionKey) return null;
        if(region.DraftImage is { } draft) return SaveImage(region,draft);
        if(!await HasMatchingPdfAsync(doc,token)) throw new InvalidDataException("原件发生变化，请重新关联。");
        var service = new PdfAnnotationService(_services.Renderer);
        var clip = region.TextLines is { Count: > 0 } lines
            ? await service.CaptureExcerptAsync(doc.Layout, region.Page, lines, region.Source.Trim(), token)
            : await service.CaptureAsync(doc.Layout, region.Page, region.Bounds, AnnotationKind.Area, region.Source.Trim(), token);
        if(_closing || _snapshot!=doc || _regionKey!=region.Key)return null;
        var saved = clip with { Label = region.Label, IsMargin = true, MarginTranslation = translation ?? "" };
        return SaveImage(region,saved);
    }

    private PageAnnotation SaveImage(MarginPassage region,PageAnnotation saved)
    {
        if (_marginPositions.Remove(region.Key,out var pos)) _marginPositions[AreaKey(saved.Id)]=pos;
        if(_leftMargins.Remove(region.Key,out var left)) _leftMargins[AreaKey(saved.Id)]=left;
        if(_expandedMargins.Remove(region.Key)) _expandedMargins.Add(AreaKey(saved.Id));
        _regionKey=AreaKey(saved.Id); _pendingArea=null; _areaEdited=false;
        PageNotes.SaveMargin(saved);
        PlanSave(true);
        return saved;
    }

    private async Task TranslateAreaAsync()
    {
        if (Busy || !_marginMode || _regionKey==null || _snapshot==null || _pendingArea?.DraftImage!=null) return;
        var text=PendingSource();
        if(text.Length is 0 or >8000)
        { Notify("请先核对选中文字，单次圈译支持 1 至 8000 个字符。",true);return; }
        if (QuickSelection.IsSensitive(text))
        { Notify("选区可能含敏感信息，请先移除后再译。",true); return; }
        if(!ReadyForModel()) return;
        var key=_regionKey;
        var block=new DocumentBlock {Id="area", PageNumber=1, Kind=DocumentBlockKind.Body,
            Text=text,Rect=ScreenRect.Empty,SourceHash=DocumentBlock.ComputeSourceHash(text,DocumentBlockKind.Body,0),
            Direction=QuickSelection.Prepare(text)?.Direction??Core.Translation.TranslationDirection.EnglishToChinese};
        var layout=new DocumentLayout { Kind=DocumentKind.Pdf, Title="", Blocks=[block] };
        using var task=_task=new CancellationTokenSource();
        _translating=true;
        _marginError="正在翻译选区…"; _marginStream="";
        UpdateControls(); DrawMarginPage(false);
        try
        {
            var result=await _services.Translator.TranslateSelectionAsync(layout,new HashSet<string>{"area"},
                _terms.Where(term=>term.AppearsIn(text)).ToArray(),null,task.Token,
                new CoalescingTranslationProgress(Dispatcher,partial=>
                {
                    if(_closing || _task!=task || key!=_regionKey || task.IsCancellationRequested)return;
                    _marginStream=partial;
                    if(!Margins.UpdatePreview(key,partial)) DrawMarginPage(false);
                }),TrackRetry(task,area:true));
            task.Token.ThrowIfCancellationRequested();
            if (_closing || key!=_regionKey) return;
            var final=result.Layout?.Blocks.FirstOrDefault();
            if(final is not {Status:DocumentBlockStatus.Done, Translation:{Length:>0}})
            { _marginError="圈译暂未完成，请重试。已保存的内容保持原样。";return; }
            var saved=await RetainCircleAsync(final.Translation,task.Token);
            if(saved!=null) Notify("圈译已收进原页笔记，原图、选区文字与译文会一起导出。");
            _marginError="";
        }
        catch(OperationCanceledException) { _marginError="已取消，原有内容保持不变。"; }
        catch(Exception ex) when(ex is not OutOfMemoryException) { _marginError="翻译或截取原图失败，选区已保留，请核对后重试。"; }
        finally
        {
            _task=null;_translating=false;_marginStream="";
            if(!_closing)
            {
                UpdateControls();
                DrawMarginPage(false);
                if (_marginError.Length>0) Notify(_marginError,true);
            }
        }
    }

    internal async Task KeepBeforeUsingAsync()
    {
        if (_pendingArea==null)return;
        await FileOperation("正在保留选区…",async token=>{ await RetainCircleAsync(null,token); });
        DrawMarginPage(false);
    }

    // 只取当前可见的最终文字和原页定位。完整双语笔记仍走原有 Markdown 导出。
    internal void CopyMargin(bool withLocation)
    {
        if (Busy || !_marginMode || Current is not { } row || !Margins.TargetInView() ||
            Margins.Selected is not { } item || item.Key!=(_regionKey??row.Block.Id)) return;
        var translated=!string.IsNullOrWhiteSpace(item.Target);
        var text=translated ? item.Target : item.Area ? PendingSource() : item.Source;
        if (string.IsNullOrWhiteSpace(text)) { Notify("请先核对框内文字。"); return; }
        if (!withLocation || item.Graphic) { Copy(text,translated ? "已复制译文。" : "已复制原文。"); return; }
        var at=item.Area ? $"第 {item.Page} 页 · 圈选" : row.Reference;
        var kind=translated ? !item.Area && row.IsRevised ? "修订译文" : "译文" :
            item.Area ? _areaEdited ? "手校文字" : "框内文字" : "原文";
        var review=translated && !item.Area && row.HasProblem ? " · 待核对" : "";
        Copy($"{text.TrimEnd()}\n〔PDF {at} · {kind}{review}〕","已复制文字与原页定位，未附文件名和批注。");
    }

    private async void MarginRequest(string action)
    {
        if(!_marginMode || Busy || Current is not { } row)return;
        switch(action)
        {
            case "Auto":
                Notify("选中即译已开启。点段会发送本段、标题和小节。划词或框选只提交选文和命中词对。");
                break;
            case "Back": SetMargins(false); break;
            case "Previous": MarginPage(Margins.CurrentPage-1); break;
            case "Next": MarginPage(Margins.CurrentPage+1); break;
            case "Nav": _marginNav=!_marginNav; ApplyPanels(); break;
            case "Notes": ShowNoteIndex(); break;
            case "Underline":
                if (SelectedRegion is { TextLines.Count: > 0 } annotation)
                {
                    var mark = annotation.Markup ?? new MarginMarkup();
                    Margins.NoteTools.Change(mark with { UnderlineOnly = !mark.UnderlineOnly });
                }
                break;
            case "AttachSelection": TryPasteSelection(false); break;
            case "FormulaSource":
                if (Margins.SourceRegion() is not { } original)
                {
                    Notify("原页仍在加载，请稍后再核对。");
                    return;
                }
                PictureDetail.OpenSource(Margins.FormulaSource, original, Margins.Comment,
                    $"原页核对　·　第 {Margins.CurrentPage} 页　·　{Margins.Selected?.Label}", Margins.NoteTools);
                break;
            case "Close": ClearRegion(); _dismissed=true; DrawMarginPage(false);break;
            case "Copy": CopyMargin(Keyboard.Modifiers==ModifierKeys.Shift); break;
            case "Translate":
                if(!Margins.TargetInView() || Margins.Selected?.Key!=(_regionKey??row.Block.Id))
                {
                    Notify("请先在原页点选要翻译的段落，或拖框选取文字。");
                    return;
                }
                if (_regionKey!=null) await TranslateAreaAsync(); else await TranslateAsync("Single");
                break;
            case "Annotate":
                if(_pendingArea!=null) await KeepBeforeUsingAsync();
                if(SelectedRegion is { } region)
                {
                    SetWriting(true);PageNotes.Open(region);PagePreview.LocateAnnotation(region);
                }
                else SetWriting(true);
                break;
            case "Write":
                if (_pendingArea!=null) await KeepBeforeUsingAsync();
                else if(_regionKey==null)
                {
                    if(Margins.Selected is { Graphic:true } graphic)
                    {
                        if (row.Block.SkipReason==ReadingGuide.PageImageReason)
                        {
                            Notify("在原页拖框，截取要配上笔记的区域。");
                        }
                        else await PictureNoteAsync(graphic.Page,graphic.Bounds,PageAnnotationPolicy.KindOf(row.Block.Kind),graphic.Source);
                        return;
                    }
                    if(row.Note==null) QuickNote();
                }
                DrawMarginPage(false);
                FocusComment();
                break;
            case "Collect": await ChoosePadAsync(); break;
            case "Reference": PreviewReference(); break;
        }
    }

    private bool MarginKey(Key key,ModifierKeys modifiers)
    {
        if (Busy || Home.IsVisible || _snapshot == null) return false;
        if (modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N)
        {
            ShowNoteIndex();
            return true;
        }
        if (_snapshot.Layout.Kind != DocumentKind.Pdf) return false;
        if (key == Key.T && modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            ToggleMargins();
            return true;
        }
        if(!_marginMode)return false;
        if (ReferenceDrawer.IsVisible && key==Key.Escape) { HideReference(); return true; }
        if (ReferenceDrawer.IsVisible && modifiers==ModifierKeys.Control && key==Key.Enter)
        {
            Notify("按 Enter 前往引用，或按 Esc 收起预览。");
            return true;
        }
        var editing=Margins.IsTyping || Keyboard.FocusedElement is
            System.Windows.Controls.Primitives.TextBoxBase { IsReadOnly:false } or
            System.Windows.Controls.PasswordBox or System.Windows.Controls.ComboBox or System.Windows.Controls.ComboBoxItem;
        if (key == Key.V && modifiers == ModifierKeys.Control && !ReferenceDrawer.IsVisible &&
            (Margins.RegionText.IsKeyboardFocusWithin ||
                !editing && Margins.Viewport.IsKeyboardFocused && (Margins.TextSelection != null || Margins.RegionText.IsVisible)))
            return TryPasteSelection(true);
        if (modifiers==ModifierKeys.Control && key==Key.Enter)
        {
            // 圈选文字是提交对象。搜索、页码与私人批注中的快捷键不能翻译背景段落。
            if (!editing || Margins.RegionText.IsKeyboardFocusWithin) MarginRequest("Translate");
            return true;
        }
        if(editing)
        {
            if(key==Key.Escape && Search.IsKeyboardFocusWithin)
            {
                Search.Clear();
                RunSearch();
                Margins.Viewport.Focus();
                return true;
            }
            if(key==Key.Escape && Margins.IsTyping){Margins.Viewport.Focus();return true;}
            return false;
        }
        if (key == Key.V && modifiers == ModifierKeys.Control && Margins.NoteTools.IsVisible &&
            Margins.TextSelection == null && !ReferenceDrawer.IsVisible && Margins.Viewport.IsKeyboardFocusWithin)
            return Margins.NoteTools.TryPaste(false);
        if (modifiers==ModifierKeys.Control && key==Key.C && Margins.Viewport.IsKeyboardFocused &&
            Margins.Selected is { Source.Length:>0 } selected && Margins.TargetInView())
        {
            Copy(selected.Source,"已复制页边对应的原文。");
            return true;
        }
        if (modifiers==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.C && !ReferenceDrawer.IsVisible)
        {
            CopyMargin(true);
            return true;
        }
        if (modifiers==ModifierKeys.Control && key is Key.Add or Key.OemPlus or Key.Subtract or Key.OemMinus or Key.D0)
        {
            Margins.ZoomTo(key==Key.D0?"Width":key is Key.Add or Key.OemPlus?"More":"Less");
            return true;
        }
        if(modifiers!=ModifierKeys.None)return false;
        switch(key)
        {
            case Key.Escape when _notebookOrigin==null:
                if(_pendingArea!=null) MarginRequest("Close");
                else if(_focus) { _focus=false; ApplyPanels(); }
                else SetMargins(false);
                break;
            case Key.PageDown: MarginPage(Margins.CurrentPage+1);break;
            case Key.PageUp: MarginPage(Margins.CurrentPage-1);break;
            case Key.E: MarginRequest("Write");break;
            case Key.F11: _marginNav=false; _focus=!_focus;ApplyPanels();break;
            default:return false;
        }
        return true;
    }
}
