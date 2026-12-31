using System.Windows;
using LightTranslate.Core.Documents;

namespace LightTranslate.App;

public partial class ReadingWindow
{
    private void Find_Click(object sender, RoutedEventArgs args) => ShowActions();

    internal void ShowActions()
    {
        if (Busy || Actions.IsVisible) return;
        ScopePopup.IsOpen = AppearancePopup.IsOpen = ExportPopup.IsOpen = ComparePopup.IsOpen = false;
        var reading = _snapshot is not null && Home.Visibility != Visibility.Visible;
        var settings = _services.Settings();

        void Tool(string name, string key, string icon, string search, string action) =>
            Actions.Add(name, key, icon, search, () => HomeAction(action));

        Actions.Add("操作手册", "F1", "IBook", "帮助 键盘 说明 指南", () => ReadingGuideWindow.Open(this));
        if (Library is not null)
        {
            if (!Library.Paused) Tool("批量导入文献", "", "IOpen", "多个 文件 入库", "Import");
            Tool("文献库", "Ctrl+L", "IShelf", "最近 收藏 方向 搜索 版本 历史", "Shelf");
            Tool("研究笔记", "", "INote", "文稿 汇编 跨文献 图表", "Notebooks");
            Tool("新建研究笔记", "", "IPageEdit", "编辑 图文", "NewNotebook");
            Tool("文献对比", "", "IGrid", "多篇论文 实验结果 数据集 方法", "Matrix");
        }
        if (reading)
        {
            if (HasNotes) Actions.Add("按颜色和记号查找笔记", "Ctrl+Shift+N", "INote", "筛选 配图 图注 高亮 疑问 索引", ShowNoteIndex);
            Actions.Add("方法导读", "F4", "IPicture", "框架图 论文方法 步骤 串讲 复述 手写 笔记", () => _ = OpenMethodAsync());
            if (_snapshot?.Layout.Kind == DocumentKind.Pdf)
                Actions.Add(!_pdfAvailable ? "关联原件并恢复页边译注" : _marginMode ? "返回段落阅读" : "页边译注",
                    "Ctrl+Shift+T", "IPageEdit", "PDF 原页 圈译 旁注 划线 关联", ToggleMargins);
            if (_pdfAvailable && (PageNotes.Annotations.Count>0 || _rows.Any(r=>r.HasTranslation || r.Note!=null)))
                Actions.Add("导出原页与两侧译注 PDF","","IExport","页边 旁注 导出 原文",()=>_ = ChooseOutputAsync("MarginPdf"));
            if (_marginMode && Margins.Selected is { Graphic:false } && Margins.TargetInView())
                Actions.Add("复制文字和原页位置","Ctrl+Shift+C","ICopy","出处 纯文本 页码 段落 定位",()=>CopyMargin(true));
            if (_pdfAvailable) Actions.Add("整页阅读 PDF", "Ctrl+Shift+P", "IFile", "原始版式", ShowOriginal);
            if (Library is not null) Actions.Add("整理到研究笔记", "Ctrl+J", "IPageEdit", "跨论文 图表 公式", () => _ = ChoosePadAsync());
            if (Library is { Paused: false } && CurrentPad() is { } destination)
                Actions.Add("追加到「" + destination.Book.Title + "」", "Ctrl+Shift+J", "INote", "收集 取材 不切换窗口", () => _ = ChoosePadAsync(true));
            if (_snapshot?.Layout.Kind == DocumentKind.Pdf)
                Actions.Add(_writing ? "返回正文" : "原页笔记", "Ctrl+M", "IPageEdit", "pdf 图片 图表 公式 单字 批注", () => SetWriting(!_writing));
            if (!_writing)
            {
                Actions.Add("检索全文与笔记", "Ctrl+F", "ISearch", "搜索 查找 文献", () =>
                {
                    ShowNavigation();
                    Search.Focus();
                    Search.SelectAll();
                });
                Actions.Add("查看本段引用", "R", "IBook", "图表 定义 引文 就地", () => PreviewReference());
                Actions.Add("快速摘录", "E", "INote", "仅收录 不打断", QuickNote);
                Actions.Add(Current?.Flagged == true ? "取消手动标记" : "手动标记待核对", "M", "IFlag", "标记 存疑", MarkCurrent);
                Actions.Add("下一段", "J", "IDown", "向下", () => Step(1));
                Actions.Add("上一段", "K", "IBack", "向上", () => Step(-1));
                if (_back.Count > 0) Actions.Add("返回跳转前的位置", "Alt+←", "IBack", "后退", () => MoveHistory(_back,_forward));
                if (_forward.Count > 0) Actions.Add("前进到刚才的引用", "Alt+→", "IForward", "前进", () => MoveHistory(_forward,_back));
                Actions.Add("摘录当前段落", "Ctrl+D", "INote", "笔记 批注 收藏", () => InspectorAction("Note"));
                Actions.Add(_focus ? "退出专注阅读" : "专注阅读", "F11", "IFocus", "隐藏 侧栏",
                    () => Focus_Click(this, new RoutedEventArgs()));
                Actions.Add("阅读排版", "", "IBook", "字体 行距 暖纸 夜读 缩放", () => AppearancePopup.IsOpen = true);
            }
            Actions.Add("保存研读存档", "Ctrl+S", "ISave", "加密 qyread", () => _ = SaveAsync());
            if (HasNotes)
                Actions.Add("导出飞书版笔记", "Ctrl+Shift+E", "IExport", "飞书 文档 Word 图片 docx", () => _ = ChooseOutputAsync("Feishu"));
            if (HasNotes)
                Actions.Add("导出研读笔记", "", "IExport", "Word PDF Markdown docx md", () => _ = ChooseOutputAsync("Notes"));
            Actions.Add("返回研读台", "", "IHome", "首页 片段", () => ShowHome(true));
        }
        else
        {
            if (_snapshot is not null) Tool("继续研读", "", "IBook", "当前文献", "Continue");
            Actions.Add("输入研读片段", "", "IPen", "粘贴 文本 摘要", () => Home.InputBox.Focus());
        }
        Tool("打开文档", "Ctrl+O", "IOpen", "全文 研究 文献 论文 PDF Markdown md", "Open");
        Tool("打开研读存档", "", "IBookmark", "文件 qyread", "Resume");
        if (!LocalOnly)
        {
            Tool("生词本", "", "IShelf", "词汇 复习 Anki", "Vocabulary");
            Tool("版式翻译", settings.DocumentHotkey, "IPages", "对照文档 PDF", "Layout");
            Tool("截图翻译", settings.OcrHotkey, "IScan", "图像 OCR", "Ocr");
            Tool("截图取字", "", "ITextScan", "本地提取 OCR", "Extract");
            Tool("中文译英", settings.ChineseToEnglishHotkey, "IPen", "写作 翻译 英文", "English");
            if (Home.OpenCollected.Visibility == Visibility.Visible) Tool("摘录夹", "", "IStack", "划词 摘录", "Collected");
            Tool(settings.IsSelectionEnabled ? "暂停全局划词" : "启用全局划词", "", "ICursor", "选中 取词 直译", "Selections");
            Tool("设置", "", "ISettings", "配置 模型 快捷键 隐私", "Settings");
        }
        Tool("研读双峰曲面公式", "", "IChart", "科研 高斯函数 图示 数学 示例", "SurfaceExample");
        Tool("试读双语示例", "", "IBook", "示例 数据 核对", "Example");
        Tool("试读方法图导读", "", "IPicture", "方法导读 复述 教学 手写 原图 框架图", "MethodExample");
        Tool("试写原页笔记", "", "IPageEdit", "示例 图表 公式 单字", "NoteExample");
        Tool("试写页边图文笔记", "", "IPen", "示例 译注 粘贴 截图 颜色 高亮 公式 圈画", "MarginExample");
        Actions.Open();
    }
}
