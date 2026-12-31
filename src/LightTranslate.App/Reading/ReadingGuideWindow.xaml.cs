using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using RadioButton = System.Windows.Controls.RadioButton;

namespace LightTranslate.App;

public partial class ReadingGuideWindow : Window
{
    private record Entry(int Page, string Key, string Title, string Instructions);
    private static readonly Entry[] Topics =
    [
        new(0,"Ctrl+O  /  Ctrl+L","打开文献，回到上次的位置","打开文件或在文献库按标题、内容查找。多篇 PDF 和 Markdown 可以一起拖到书桌上。"),
        new(0, "F4", "对着图读懂方法，或按正文梳理", "打开论文后进入“方法导读”。点图中文字核对相关原句。框选自己的图片也可以讲解。没有框架图时选择按正文梳理。勾选“自己复述”先写答案，揭晓后再决定是否追加到笔记。Ctrl+K 搜索“试读方法图导读”可用内置讲稿练习。"),
        new(0,"Ctrl+Shift+T","在原 PDF 旁边读译文","原件丢失时，从页边译注入口重新关联。点摘要标题或正文看完整摘要，Ctrl+Enter 翻译。双击选词，三击选整段。拖选锁定起笔栏，长选文直接显示在页边。Shift 加单击或方向键可微调。Ctrl+C 复制，E 写笔记。按住 Alt 拖框圈译。"),
        new(0,"文献分类","在书桌与文献库按课题阅读","按题名、摘要和关键词在本机智能归类。手动移动可更正，移到未分类后不再推断。勾选文献，在上方选择“恢复智能分类”即可重新归类。在文献库左下角输入分类名，按回车创建。拖入已有文献，或勾选多篇后在上方统一归类。文件可以直接拖到分类上导入，原件留在原位置。书桌的分类可直达相应文献。"),
        new(0,"图文笔记","把原图和想法记在一起","直接点击图表或从空白处拖框，松手后在页边配文。输入后保留原图和页码，不触发自动翻译。按 Ctrl+J 收录到研究笔记。"),
        new(0,"左右两侧","把译注摆到合适的位置","布局菜单可以选左右两侧、仅左侧或仅右侧。拖动标题移位，点箭头换边。点图钉可同时展开多条。卡片较窄时，复制和固定在“…”里。"),
        new(0,"核对原式","确认分子、分母与上下标","点“核对原式”看原页的实际排版。双击排好的公式放大，右键复制完整 LaTeX。过长的公式可横向滚动。遇到不支持的写法会保留源码。"),
        new(0,"Page Up / Down","在原文翻页","也可输入页码按回车，或用滚轮连续阅读上下页。Ctrl+滚轮围绕光标缩放。按住空格拖动或用鼠标中键拖动平移，Shift+滚轮横移。适宽可复位。拖动页边分隔线改变宽度。"),
        new(0,"J  /  K","逐段阅读","下一段、上一段。按 F11 收起两侧，点击百分比调整字号、纸色与行距。"),
        new(0,"R  /  Shift+R","不离开正文就能看图表和引文","按 R 查看本段引用，再按切换。按 P 固定对读，Enter 转到原文，Esc 收起。"),
        new(0,"Alt+←  /  Alt+→","在跳转位置之间往返","跳转前的选段和滚动位置一起保留。阅读引用后可直接回到原处。"),
        new(0,"E  /  M","摘录或标记","E 收录当前原句或段落。按 M 留下手动标记，重按取消。已有批注不会被覆盖。"),
        new(0,"Ctrl+P","查看 PDF 原页","Ctrl+Shift+P 切换整页阅读，Page Up 和 Page Down 翻页。按 Ctrl+M 进入原页笔记。"),
        new(0,"Ctrl+K","找一项功能","输入动作、快捷键或关键词。只列出当前状态可用的操作。单键阅读指令在文字输入框里停用。"),

        new(1,"Ctrl+V","把截图放进页边笔记","先选中原文或点“写笔记”，再按 Ctrl+V。复制的内容同时有文字和图时，点“粘图”单独取图。也可以把 PNG、JPEG 或 BMP 拖进笔记。按 Ctrl+K 搜“试写页边图文笔记”可以先试操作。"),
        new(1,"圈画","在图片上做标记","点配图，选画笔、荧光笔、画圈、矩形、箭头或橡皮。数字 1 到 6 换色，Ctrl+Z 撤销，Ctrl+Y 重做，Ctrl+S 放回笔记。右键配图可复制、另存或调整顺序。放大原图后点“圈画到笔记”可保留一份标注副本。"),
        new(1,"Ctrl+Shift+N","按颜色找回原文","拖选后点色点即可保留高亮。星号表示重点，问号表示疑问，打勾表示已核对。再点同一个记号可取消。打开笔记索引后，选择颜色或记号，也可搜索图注。导出时确认范围及是否带配图。"),
        new(1,"Ctrl+S","保存带笔迹的图文笔记","离线试读需手动保存。含新标记、配图或笔迹的研读文件要在同一个 Windows 账户下用轻译 2.6 或更高版本打开。跨电脑阅读请导出 Word、PDF 或 Markdown。"),
        new(1, "图文手写", "边看论文边做独立方法笔记", "在导读里输入自己的讲法或点手写。原图或阅读路线会随第一条笔记独立保留。整理到笔记会加入本次讲解和已存批注。飞书稿将图片和笔迹嵌入 Word 文件，仅写到本机。"),
        new(1, "看大图", "放大原图后继续写", "点开笔记里的缩略图，滚轮缩放。按 E 在图下继续编辑原批注，Esc 返回。"),
        new(1,"Ctrl+M","从 PDF 取图、表、公式或字符","点“点注”选中整块，点“单字”取变量或字母。识别范围不准时用“框选”手动取图。"),
        new(1,"Ctrl+J","选择要加入的研究笔记","选择当前项、筛选结果或整篇材料。原图、位置、摘录和个人评论会一起保留。"),
        new(1,"Ctrl+Shift+J","连续取材","目标笔记本仍开着且允许自动保存时，只追加当前一项，不切换窗口。"),
        new(1,"/  或  Ctrl+/","在笔记里找图和原句","在正文行首按 /，再输入图注或关键词。↑ ↓ 选择，Enter 插入。连续按两次 / 输入普通斜杠。"),
        new(1,"Ctrl+F","在笔记中定位","输入“表格”“公式”或“批注”等关键词。Ctrl+Shift+F 在取材栏查找当前论文材料。"),
        new(1,"Alt+←","回查出处","从带出处的条目回到论文，按 Esc 返回笔记。图组和对比证据可逐项点击。"),
        new(1,"Ctrl+Enter","插入下一段","在大纲拖动条目可调整顺序，也可将素材拖进正文。按 Ctrl+S 保留版本，F11 专注书写。"),

        new(2,"查用法","比较本文里同一个词的译法","选中原文后点“查用法”，输入候选译名。点击例句定位原文，可单看差异。查找在本机进行。"),
        new(2,"指定译名","让后续翻译使用同一词对","已经译过的段落不会被改写。相近词形只用作参考。“用于本次划词与中译英”在退出时清空。"),
        new(2,"Ctrl+Enter","翻译当前段","文献按段翻译，书桌从片段进入。在线翻译、提问或精校会请求模型。"),
        new(2,"全局划词","拖选后再决定下一步","在其他应用选中原文，用划词工具栏查译、朗读、取原文或收集。快捷键以设置中的当前配置为准。"),
        new(2,"本机辨义","按搭配选择释义","如 precision 可按分类、计算或测量选择。复制、摘录和新建生词都跟随当前选择。"),
        new(2,"更多","整理跨应用摘录","在划词卡展开生词本、朗读译文或将摘录夹移入研读台。摘录夹是临时的，退出前请整理保存。"),

        new(3,"文献对比","比较最多四篇文献","按方法、数据集、结果、局限和待验证问题填写。点击单元格下方的 + 证据，或在空白单元格输入 /。"),
        new(3,"关联证据","保留结论背后的原图或原句","只关联时保留原文字。“填入并关联”会在原有文字后追加。可一步撤销最近一次操作。"),
        new(3,"生成对比笔记","保留原表和证据编号","预览和导出时，单元格编号对应文末“对比证据与出处”。凭编号可在打印稿或飞书文档里找到依据。"),
        new(3,"页边译注 PDF","保留论文原页和两侧批注","从阅读器的导出菜单选“原页与两侧译注”。只导出带译文或笔记的原页，包含原文和个人批注。"),
        new(3,"Ctrl+E","从研究笔记导出","点导出按钮旁的小箭头，选择整篇、本节、当前条目或新增改动。支持飞书版、Word、PDF 与 Markdown。"),
        new(3,"Ctrl+Shift+E","从阅读器导出飞书版","生成本地 Word 文件。原图已嵌入，表格块可编辑。Markdown 的图片文件夹需要与正文一起保留。"),
        new(3,"飞书导入","使用本地的 .docx","在飞书云文档中选“上传及导入”，选择导入为在线文档，再选 Microsoft Word。请先确认分享范围。轻译不会自动上传。")
    ];
    private int _page;
    internal ReadingGuideWindow(int page = 0)
    {
        InitializeComponent();
        Width = Math.Clamp(SystemParameters.WorkArea.Width-30,MinWidth,Width);
        Height = Math.Clamp(SystemParameters.WorkArea.Height-30,MinHeight,Height);
        new[] { ReadTab, WriteTab, GlossTab, ProveTab }[Math.Clamp(page,0,3)].IsChecked = true;
        PreviewKeyDown += OnGuideKey;
    }

    internal static void Open(Window owner, int page = 0)
    {
        if (owner.OwnedWindows.OfType<ReadingGuideWindow>().FirstOrDefault() is { } guide)
        {
            if (guide.WindowState == WindowState.Minimized) guide.WindowState = WindowState.Normal;
            guide.Activate();
            return;
        }
        new ReadingGuideWindow(page) { Owner = owner }.Show();
    }
    private void OnGuideKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        { e.Handled = true; Filter.Focus(); Filter.SelectAll(); }
        if (e.Key is Key.Escape or Key.F1) { e.Handled = true; Close(); }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Choose(object sender,RoutedEventArgs e)
    {
        if (sender is not RadioButton { Tag: string tag } || Rows == null) return;
        _page = int.Parse(tag,System.Globalization.CultureInfo.InvariantCulture);
        if (Filter.Text.Length > 0) Filter.Clear(); else Render();
    }
    private void FilterChanged(object sender, TextChangedEventArgs e) { if (Rows != null) Render(); }
    private void Render()
    {
        Rows.Children.Clear();
        Hint.Visibility = Filter.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var query = Filter.Text.Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        var visible = Topics.Where(item => query.Length == 0 ? item.Page == _page :
            query.All(word => (item.Key + item.Title + item.Instructions).Contains(word,StringComparison.OrdinalIgnoreCase)));
        foreach (var item in visible)
        {
            var line = new DockPanel { Margin = new Thickness(1,9,0,10) };
            var key = new TextBlock { Text = item.Key, Width = 146, FontSize = 13, TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,2,9,0) };
            key.SetResourceReference(TextBlock.ForegroundProperty, "ReaderAccent");
            line.Children.Add(key);
            var note = new StackPanel();
            note.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold,
                FontSize = 14.5, TextWrapping = TextWrapping.Wrap });
            note.Children.Add(new TextBlock { Text = item.Instructions, Style = (Style)FindResource("Quiet"),
                LineHeight = 20, FontSize = 13, Margin = new Thickness(0,4,0,0), TextWrapping = TextWrapping.Wrap });
            line.Children.Add(note);
            var border = new Border { Child=line, BorderThickness = new Thickness(0,0,0,1) };
            border.SetResourceReference(Border.BorderBrushProperty,"ReaderLine");
            Rows.Children.Add(border);
        }
        if (Rows.Children.Count == 0) Rows.Children.Add(new TextBlock { Text = "没有找到相关操作，试试“公式”或“出处”。", Margin = new Thickness(6,18,0,0) });
        Foot.Text = query.Length == 0 ? "阅读或写笔记时，按 F1 打开本机手册。" : "正在搜索所有章节。清空输入回到当前章节。";
        Scroll.ScrollToTop();
    }
}
