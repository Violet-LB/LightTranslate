# 架构与入口

轻译的组合入口为 [App.xaml.cs](../src/LightTranslate.App/App.xaml.cs)。完整版先检查单实例，加载模型配置和生词本，再初始化文档服务、托盘和全局快捷键。`--background` 只在后台启动，`--resume-last` 可请求继续上次阅读。`--offline` 进入本地研读，不初始化全局划词或在线模型配置。

| 模块 | 边界与入口 |
| --- | --- |
| [Core](../src/LightTranslate.Core) | .NET 8 领域逻辑。文本规则、版面、阅读和选区几何不依赖 WPF。 |
| [Infrastructure](../src/LightTranslate.Infrastructure) | 引用 Core，目标为 Windows。处理 Win32、UI Automation、HTTP、PDF、OCR、字体和持久化。项目启用 WPF。 |
| [App](../src/LightTranslate.App) | 引用以上两个项目。用 WPF 展示窗口，使用 WinForms 通知区域。 |
| [测试](../tests) | 解决方案包含两个 xUnit 项目。独立 WPF 冒烟程序另行构建，按工作流组织断言。 |

## 从 PDF 到笔记

1. [PdfLayoutExtractor](../src/LightTranslate.Infrastructure/Documents/PdfLayoutExtractor.cs) 读取页面。分栏、段落和标题判定使用 [Documents](../src/LightTranslate.Core/Documents) 下的规则。PdfTextLayerProbe 负责识别文字层可用性，不能按文件名把它当作调试工具。
2. [MarginPaper](../src/LightTranslate.App/Reading/MarginPaper.xaml) 显示当前页和页边卡片。其 Selection 分部处理手势，Scroll 分部维护跨页偏移和相邻页预读。屏幕坐标转换和选文范围属于不同层次。
3. [ReadingWindow.Margins](../src/LightTranslate.App/Reading/ReadingWindow.Margins.cs) 协调原段、临时选区、截图和笔记。改动时分别检查选中、发送、保存和取消。不要把评论混进翻译请求。
4. [StudyLibrary](../src/LightTranslate.Infrastructure/Reading/StudyLibrary.cs) 管理本地索引和版本。[SmartTopics](../src/LightTranslate.Infrastructure/Reading/SmartTopics.cs) 推断主题，手动分类优先。旧存档的兼容处理见 [PdfStudyUpgrade](../src/LightTranslate.Infrastructure/Reading/PdfStudyUpgrade.cs)。

## 图文批注与数学排版

[MarginMarkup](../src/LightTranslate.Core/Reading/MarginMarkup.cs) 分别挂在段落、原页选区和收录后的研究笔记上。模型翻译仍只接收原来的文档布局和选文。图片在 STA 线程读取数据对象，后台解码，结果写回前核对当前笔记。带标记的论文快照升级到格式 2，避免旧版重存时丢字段。

[MathTextParser](../src/LightTranslate.Core/Text/MathTextParser.cs) 的 Parse 用于保护提交翻译的内容。ParseForDisplay 扩展了界面和导出可识别的公式形式，保留源串。WPF 根据原文区间恢复选择内容，按相同边界复用已排好的公式。原件文字层无法保留分式结构时，可查看原页像素。

交互依据、边界和专项检查命令见[页边图文笔记的设计与验证](annotation-design.md)。

## 桌面与外部服务

[取词控制器](../src/LightTranslate.App/SelectionTranslationController.cs) 调用基础设施的选区读取服务。全局取词、PDF 原页取字与 OCR 入口彼此独立。翻译服务位于 [Translation](../src/LightTranslate.Infrastructure/Translation)，导出和可选的 BabelDOC 适配见 [Documents](../src/LightTranslate.Infrastructure/Documents)。保留测试替身和离线入口，避免在通用回归中依赖用户凭据。

[模型配置和数据存储](configuration.md) · [阅读指南](reading-workspace.md) · [回归规范](../CONTRIBUTING.md)
