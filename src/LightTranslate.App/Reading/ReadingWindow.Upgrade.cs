using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using LightTranslate.Core.Reading;
using LightTranslate.Infrastructure.Reading;
using Button=System.Windows.Controls.Button;
using ListBox=System.Windows.Controls.ListBox;
using HorizontalAlignment=System.Windows.HorizontalAlignment;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private async Task<StudyData> TryReparseAsync(StudyData old,CancellationToken token)
    {
        if(old.Paper is not { } saved || !PdfStudyUpgrade.Needed(saved))return old;
        WorkingLabel.Text="正在从原 PDF 恢复分栏和论文结构…";
        try
        {
            var result=await _services.Translator.ReadAsync(saved.Layout.SourcePath,token);
            token.ThrowIfCancellationRequested();
            if(result.Layout==null || !await HasMatchingPdfAsync(saved,token))return old;
            return await Task.Run(()=>PdfStudyUpgrade.Reconcile(old,result.Layout),token);
        }
        catch(Exception ex) when (StudyLibrary.StorageError(ex)) { return old; }
    }

    private static string UpgradeMessage(ReadingSnapshot paper) => paper.Previous.Count>0
        ? $"已恢复论文结构。{paper.Previous.Count} 条无法逐段匹配的旧内容可在下方「旧版记录」中查看。"
        : "已从原文更新论文结构。";

    private void Legacy_Click(object sender,RoutedEventArgs e)
    {
        if(_snapshot is not { Previous.Count:>0 } doc || Busy) return;
        var list=new ListBox { BorderThickness=new Thickness(0), Width=190, ItemsSource=doc.Previous,
            ItemContainerStyle=(Style)FindResource("MarginRow"),DisplayMemberPath="Label",Margin=new Thickness(0,0,18,0)};
        list.SetResourceReference(BackgroundProperty,"ReaderRail");
        var text = new MathTextView { Role = ReadingRole.Translation, Padding = new Thickness(10) };
        text.FormulaCopyRequested += CopyFormula;
        var attachments = new StackPanel { Margin = new Thickness(10, 0, 10, 4) };
        var content = new StackPanel { Children = { text, attachments } };
        var scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var dock=new DockPanel {Margin=new Thickness(23)};
        var title=new TextBlock { Text="旧版记录",Style=(Style)FindResource("PaperHeading") };
        var hint=new TextBlock {Text="以下记录与新段落无法逐项对应。可复制核对，不会自动写入本文或发送给模型。",
            Style=(Style)FindResource("Quiet"),Margin=new Thickness(0,8,0,16)};
        var buttons=new StackPanel {Orientation=System.Windows.Controls.Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,14,0,0)};
        var go=new Button {Content="回到原页",Style=(Style)FindResource("Soft"),IsEnabled=_pdfAvailable};
        var copy=new Button {Content="复制旧译",Style=(Style)FindResource("Tool"),Margin=new Thickness(9,0,9,0)};
        var close=new Button {Content="关闭",Style=(Style)FindResource("Outline"),IsCancel=true};
        foreach(var b in new[]{go,copy,close})buttons.Children.Add(b);
        foreach(var item in new FrameworkElement[]{title,hint,buttons,list,scroll})dock.Children.Add(item);
        DockPanel.SetDock(title,Dock.Top);DockPanel.SetDock(hint,Dock.Top);DockPanel.SetDock(buttons,Dock.Bottom);
        var dialog=new Window { Owner=this, WindowStartupLocation=WindowStartupLocation.CenterOwner, Title="旧版记录 · 轻译",
            Width=Math.Min(825,ActualWidth-20), Height=Math.Min(618,ActualHeight-20), MinWidth=480,MinHeight=340,Content=dock };
        dialog.SetResourceReference(BackgroundProperty,"ReaderPaper");
        dialog.SetResourceReference(ForegroundProperty,"ReaderInk");
        list.SelectionChanged+=(_,_) =>
        {
            if(list.SelectedItem is not PreviousPassage record)return;
            var parts=new[]{("旧译",record.Translation),("当时的原文",record.Source),("修订草稿",record.Draft),
                ("摘录",record.Note?.Excerpt),("我的笔记",record.Note?.Comment),("解读",record.Note?.Analysis)};
            text.Text=string.Join("\n\n",parts.Where(p=>!string.IsNullOrWhiteSpace(p.Item2)).Select(p=>p.Item1+"\n"+p.Item2));
            attachments.Children.Clear();
            try
            {
                foreach (var part in NotebookExport.MarkupParts(record.Note?.Markup))
                    attachments.Children.Add(new NotebookPreview { Part = part, Margin = new Thickness(0, 4, 0, 4) });
            }
            catch (System.IO.InvalidDataException)
            {
                attachments.Children.Add(new TextBlock { Text = "旧记录有配图暂时无法显示，请保留原文件。" });
            }
            scroll.ScrollToHome();
            copy.IsEnabled=record.Translation.Length>0;
        };
        copy.Click+=(_,_)=>{if(list.SelectedItem is PreviousPassage record)Copy(record.Translation,"已复制旧译。");};
        go.Click+=(_,_)=>dialog.DialogResult=true;
        list.SelectedIndex=0;
        if(dialog.ShowDialog()==true && list.SelectedItem is PreviousPassage selected)
        {
            SetMargins(true);
            MarginPage(selected.Page);
        }
    }
}
