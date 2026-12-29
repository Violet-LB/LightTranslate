<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/cover-dark.png">
  <img src="docs/images/cover-light.png" width="100%" alt="轻译 LightTranslate · 划词就能翻译，不用切换窗口">
</picture>

# 轻译 · LightTranslate

**[下载轻译 2.4.5 · Windows x64](https://github.com/Violet-LB/LightTranslate/releases/download/v2.4.5/LightTranslate-Setup-2.4.5-x64.exe)**　·　[38 秒演示视频 · 1080p](https://github.com/Violet-LB/LightTranslate/raw/refs/heads/main/docs/media/lighttranslate.mp4)　·　[版本说明与文件校验](https://github.com/Violet-LB/LightTranslate/releases/tag/v2.4.5)

轻译是一款 Windows 桌面翻译工具。在网页里读英文，在邮件里写回复，或在 PDF 里查术语，**译文就在选中的文字旁边**。不用复制粘贴，也不用在原窗口和翻译网站之间来回切换。

![网页里的英文原句和邮件中的中文草稿，在同一窗口旁显示双向译文](docs/images/selection.gif)

## 从一个词到一整段

**全局划词**　支持取词的浏览器、文档编辑器和 PDF 阅读器都能用。浮动工具栏、极简图标、快捷直译三种方式适合不同的阅读习惯。翻译卡片可固定在旁边，方便对照原文。

**双向翻译**　英文句子能直接看中文释义，中文草稿也能就地译成英文。跨行复制 PDF 时常见的断行和断词，轻译会自动整理。

**截图取字**　图片、扫描页和无法选中的文字，也能通过本地英文 OCR 提取。识别结果可单独复制或继续翻译，数学公式支持转成 LaTeX。

## 科研术语，按语境辨义

同一个 *precision*，分类任务里常指精确率，数值计算里说的是精度。轻译能在本机区分部分常用术语的学科含义，生词本还能保留词条供后续复习。

![precision 的分类、计算和测量释义](docs/images/term.png)

## 论文保留原版，译文留在页边

原 PDF 的双栏、公式和图表保持原位。摘要可以整段翻译，跨行选文会沿着起笔栏延伸。连续滚动时，上页末尾和下一页开头可以同时出现在视野里。

![双栏论文原页居中，摘要译文与图注分列两侧](docs/images/study-margins.png)

<details>
<summary>中英并排与深色阅读</summary>

![中英文逐段对照，右侧核查数值和引用](docs/images/parallel.png)

![深色主题下的段落阅读](docs/images/night.png)

</details>

## 读到哪里，笔记就记在哪里

两种模型的准确率都是 90%，为什么一个漏掉了全部正例？读图时的疑问可以和原图一起留下来。整理成研究笔记后，摘录仍带着页码和出处，随时能回到原文核对。

![从论文中摘取图表、添加评论，整理成带出处的研究笔记](docs/images/walkthrough.gif)

![研究笔记保留分类器对比图、出处和个人评论](docs/images/notebook.png)

## 按研究方向找回论文

轻译在本机根据题名、摘要、关键词和手动分类的样例推断主题。文献库支持批量整理、收藏和归档，正文、译文和批注都能检索。书桌保留最近阅读的文献、进度和常用分类。

![按研究方向分组的文献库](docs/images/library.png)

---

**系统与数据**　Windows 10 1809 及以上版本，x64。英文 OCR、部分术语速查、论文阅读、文献分类和笔记可在本机完成。在线翻译与精校使用自行配置的服务，相关文字会发送给所选服务。公式识别可按配置附带截图。

*演示中的网页和邮件为模拟场景。浮窗、阅读器和笔记界面来自轻译，使用教学样例与预置译文。*

[阅读指南](docs/reading-workspace.md) · [模型与隐私配置](docs/configuration.md) · [安装、构建与常见问题](docs/getting-started.md) · [参与开发](CONTRIBUTING.md) · [MIT 许可](LICENSE) · [第三方声明](THIRD_PARTY_NOTICES.md)
