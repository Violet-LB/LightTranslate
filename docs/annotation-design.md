# 页边图文笔记的设计与验证

## 让标记和原文保持联系

点色点即保存高亮，星号、问号和勾独立记录阅读状态。颜色同步到原文字行、边栏编号、连线和索引。单栏和双栏沿用同一套 PDF 坐标，文章里重复的文字按所在页与实际选中字行区分。窄栏把复制和固定放进更多菜单，短窗口自动收起索引里的定位分类。

- [Zotero Reader 的选文浮栏](https://github.com/zotero/reader/blob/bd8fdb86dc88fbce38fc4496195f0b67a6643470/src/common/components/view-popup/selection-popup.js) 把配色和选区操作放在一起。轻译把单行颜色放在选文旁，跨行时放在校对区。
- [Excalidraw 的常用色](https://github.com/excalidraw/excalidraw/blob/65d0ecd9010eb5aaba3e504ca7c5bf851e36489e/packages/excalidraw/components/ColorPicker/TopPicks.tsx) 用外框指示当前选色。轻译保留可直接点按的色点，也提供名称和不依赖颜色的记号。
- [Xournal++ 的剪贴板处理](https://github.com/xournalpp/xournalpp/blob/60f0c20017c5facff8a3aa659099ec4be34f4de1/src/core/control/ClipboardHandler.cpp) 区分图像和文字。轻译在编辑框中优先保留文字粘贴，另有明确的粘图按钮。Windows 的 OLE 格式转换可对照 [WPF 8 的 DataObject](https://github.com/dotnet/wpf/blob/release/8.0/src/Microsoft.DotNet.Wpf/src/PresentationCore/System/Windows/dataobject.cs)。
- 数学排版沿用项目已锁定的 [XamlMath 2.1.0](https://github.com/ForNeVeR/xaml-math/tree/v2.1.0)。命令适配和数学字形只用于显示副本。正文、复制内容和保存在本机的源串保持原样。
- [WpfMath 的系统文字字体](https://github.com/ForNeVeR/xaml-math/blob/d6f576345998777dcf7ad112da1add9bd7ad9674/src/WpfMath/Fonts/WpfSystemFont.cs)按单一字体测量字符。轻译通过其公开的 `ITeXFont` 接口分别测量中文和数学符号，让一行里能同时出现“样本”、∉ 和长箭头。
- 遇到有歧义的命令，保留原式供核对。例如 [unicode-math 与 mathtools 关于 coloneq 的讨论](https://github.com/latex3/unicode-math/issues/142)记录了不同定义，缺少原宏包信息时不能自动决定该用哪个符号。

以上项目用于核对交互和接口。新增控件、图标组合、笔迹处理与测试在本仓库实现，未引入其他阅读器的代码、图标或运行时。

## 保存边界

- 只在用户执行粘贴、拖放、选图或圈画时插图。配图按像素重编码，图注不包含文件路径。重新选中原文期间的迟到图片不能写入另一条笔记。
- 没有笔迹时只保留一份配图。有笔迹时保存底图、可编辑笔画和用于导出的预览。手写纸没有底图。原页截图独立保留。
- 阅读器不将配图、图注或个人评论附在翻译请求里。检索结果中的精确选文不参与“翻译匹配段落”。
- 仅含旧字段的研读文件仍按格式 1 写入。含新标记或配图的研读档、文献库中的论文和研究笔记需要 2.6 或更新版本。保存研究笔记时一并检查图组和表格证据，防止旧版重存时丢失嵌套配图。
- 导出文档是明文。Word 的公式图在替代文字中保留 LaTeX，PDF 文字层保留普通正文。图片不是可编辑公式。Markdown 将配图与图注写入相对路径。飞书兼容稿在本机生成，不自动上传。

## 本地专项检查

先完成[构建与窗口检查](getting-started.md)。在仓库根目录的 PowerShell 中执行以下命令。测试使用自写教学论文，在 artifacts 下新建隔离文献库。格式检查在内存中构造 OLE 对象，不读取或覆盖系统剪贴板。

```powershell
$reader = '.\tests\LightTranslate.App.SmokeTests\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.App.SmokeTests.exe'
& $reader --studio-only
& $reader --clipboard-format-only
& $reader --formula-probe
& $reader --stream-math
& $reader --studio-layout
& $reader --margin-soak 10
```

最后一项的参数是运行分钟数。它会交替调整窗口、侧栏与缩放，粘贴图片和追加批注，等真实自动保存结束，再读回每条笔记。不要把这些次数当作真实用户成功率。日常回归不要求真实手写笔、真实服务密钥或飞书云端权限。
