<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/cover-dark.png">
  <img src="docs/images/cover-light.png" width="100%" alt="轻译 LightTranslate · 划词就能翻译，不用切换窗口">
</picture>

# 轻译 · LightTranslate

**[下载轻译 2.6.0 · Windows x64](https://github.com/Violet-LB/LightTranslate/releases/download/v2.6.0/LightTranslate-Setup-2.6.0-x64.exe)**　·　[免安装版](https://github.com/Violet-LB/LightTranslate/releases/download/v2.6.0/LightTranslate-Portable-2.6.0-x64.zip)　·　[版本说明与文件校验](https://github.com/Violet-LB/LightTranslate/releases/tag/v2.6.0)　·　[38 秒演示视频](https://github.com/Violet-LB/LightTranslate/raw/refs/heads/main/docs/media/lighttranslate.mp4)

**2.6 新增页边图文笔记。** 在研读窗口按 Ctrl+K 搜索“试写页边图文笔记”，或解压免安装版后双击 `Try-Margins.cmd`。无需配置模型，就能在教学 PDF 上粘贴截图、圈画和核对公式。

轻译是一款 Windows 桌面翻译工具。在网页里读英文，在邮件里写回复，或在 PDF 里查术语，**译文就在选中的文字旁边**。不用复制粘贴，也不用在原窗口和翻译网站之间来回切换。

![网页里的英文原句和邮件中的中文草稿，在同一窗口旁显示双向译文](docs/images/selection.gif)

## 从一个词到一整段

**全局划词**　支持取词的浏览器、文档编辑器和 PDF 阅读器都能用。浮动工具栏、极简图标、快捷直译三种方式适合不同的阅读习惯。翻译卡片可固定在旁边，方便对照原文。

**双向翻译**　英文句子能直接看中文释义，中文草稿也能就地译成英文。跨行复制 PDF 时常见的断行和断词，轻译会自动整理。

**截图取字**　图片、扫描页和无法选中的文字，也能通过本地英文 OCR 提取。识别结果可单独复制或继续翻译，数学公式支持转成 LaTeX。

## 科研术语，按语境辨义

同一个 *precision*，分类任务里常指精确率，数值计算里说的是精度。轻译能在本机区分部分常用术语的学科含义，生词本还能保留词条供后续复习。

![precision 的分类、计算和测量释义](docs/images/term.png)

## 对着方法图，把论文讲清楚

**[31 秒看方法导读](https://github.com/Violet-LB/LightTranslate/raw/refs/heads/main/docs/media/method-guide.mp4)**　·　[双路检索教学论文](assets/examples/Method-example.pdf)　·　[图文手写笔记样例](https://github.com/Violet-LB/LightTranslate/releases/download/v2.5.0/LightTranslate-Method-Notes.feishu.docx)

两条路径是同时检索，还是一路等另一路？合并名次之后，为什么还要重排？**方法导读**把图留在一侧，另一侧逐步展示问题、讲解和对应原句。图中文字能定位时，当前步骤还会标出对应模块。

![双路检索框架图中的名次融合模块与对应的中文解释、原文和个人理解](docs/images/method-teaching.png)

**没有框架图也能读。** 轻译可以按正文整理阅读路线，把假设、推导、结果和证据放回各自的章节。复述练习会暂时隐藏答案和旧笔记，让你先讲一遍，再查漏补缺。

<details>
<summary>查看无图论文的阅读路线</summary>

![没有框架图的中文教学文稿，按正文梳理问题、输入、核心方法、输出与验证](docs/images/method-text-route.png)

</details>

## 论文保留原版，译文留在页边

原 PDF 的双栏、公式和图表保持原位。摘要可以整段翻译，跨行选文会沿着起笔栏延伸。选多或选少都能直接微调，保存的摘录只保留选中的字行。连续滚动时，上页末尾和下一页开头可以同时出现在视野里。

![同一张论文，左边保留分式和推导，右边给召回率图加上圈画与疑问](docs/images/margin-notes.png)

**选中文字，按 Ctrl+V 粘贴截图。** 点开配图可以用荧光笔、圈、箭头或手写标记，也能返回后再改。点色点高亮选文，按住 Shift 点色点只画下划线。星号、问号和勾分别记录重点、疑问与已核对。按 **Ctrl+Shift+N** 打开索引，可按记号、颜色或图注查找。

译文中的公式由本机排版。双击放大，右键复制原始 LaTeX。需要核实上下标时，点“核对原式”查看 PDF 原页。更多操作见[图文笔记和公式](docs/reading-workspace.md)。

[查看页边 PDF](https://github.com/Violet-LB/LightTranslate/releases/download/v2.6.0/LightTranslate-Margins.pdf)　·　[下载图文笔记 Word 样例](https://github.com/Violet-LB/LightTranslate/releases/download/v2.6.0/LightTranslate-Margins.feishu.docx)

**存档兼容性**　2.6 可读旧档。含新配图或标记的研读文件、文献库论文记录和研究笔记需要轻译 2.6 或更高版本。升级前请保留原 PDF 和旧档。

<details>
<summary>中英并排与深色阅读</summary>

![中英文逐段对照，右侧核查数值和引用](docs/images/parallel.png)

![深色主题下的段落阅读](docs/images/night.png)

</details>

## 从论文到一本独立的图文笔记

方法图、原句、你自己的解释和手写推导能一起留在研究笔记里。离开原 PDF 也能继续读写。手写笔和鼠标都能画，原笔迹可编辑。飞书兼容 Word 稿把原图和手写内容嵌入文档，正文和标题仍是文字。

![左侧查看双路检索流程图，右侧用两份排名手写演算名次融合](docs/images/method-teaching-ink.png)

两种模型的准确率都是 90%，为什么一个漏掉了全部正例？读图时的疑问可以和原图一起留下来。整理成研究笔记后，摘录仍带着页码和出处，随时能回到原文核对。

![从论文中摘取图表、添加评论，整理成带出处的研究笔记](docs/images/walkthrough.gif)

![研究笔记保留分类器对比图、出处和个人评论](docs/images/notebook.png)

## 按研究方向找回论文

轻译在本机根据题名、摘要、关键词和手动分类的样例推断主题。文献库支持批量整理、收藏和归档，题名、分类、正文、译文和批注能组合检索，命中图文笔记可以直接定位。书桌保留最近阅读的文献、进度和常用分类。

![按研究方向分组的文献库](docs/images/library.png)

---

**系统与数据**　Windows 10 1809 及以上版本，x64。英文 OCR、部分术语速查、论文阅读、文献分类和笔记可在本机完成。本机导读和内置教学稿可离线使用。在线翻译、精校和中文讲解使用自行配置的服务。在线讲解会先展示发送范围，本次附图由你单独选择。公式识别可按配置附带截图。

*演示中的网页和邮件为模拟场景。浮窗、阅读器和笔记界面来自轻译，使用教学样例、预置译文和模拟笔迹。名次计算仅为教学示例。*

[阅读指南](docs/reading-workspace.md) · [模型与隐私配置](docs/configuration.md) · [安装、构建与常见问题](docs/getting-started.md) · [参与开发](CONTRIBUTING.md) · [MIT 许可](LICENSE) · [第三方声明](THIRD_PARTY_NOTICES.md)
