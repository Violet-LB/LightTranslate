<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/cover-dark.png">
  <img src="docs/images/cover-light.png" width="100%" alt="轻译 LightTranslate · 原文在眼前，译文在页边">
</picture>

# 轻译 · LightTranslate

**在 Windows 上读英文论文，保留 PDF 原来的双栏、图表和公式。** 点一段看译文，框一张图写下想法。整理研究笔记时，还能从摘录回到论文里的那一页。

[阅读指南](docs/reading-workspace.md)　·　[配置翻译服务](docs/configuration.md)　·　[源码构建](#从源码启动)　·　[参与开发](CONTRIBUTING.md)　·　[MIT](LICENSE)

![从左栏选中摘要，把图表和评论收进研究笔记的操作演示](docs/images/walkthrough.gif)

**[下载 26 秒完整演示 · 1080p MP4 · 4.9 MB](https://github.com/Violet-LB/LightTranslate/raw/refs/heads/main/docs/media/lighttranslate.mp4)**

*演示使用轻译的真实界面、教学论文和预置译文，操作节奏经过剪辑。*

## 从一篇论文开始

### 让译文跟着原文走

把本地 PDF 拖进书桌，点摘要标题或正文，按 **Ctrl+Enter** 看整段译文。想只读一句，就从那一栏开始拖选。鼠标越过栏间空白时，选区仍留在起笔栏。双击选词、三击选段，滚轮可以连续翻页。

![双栏原页居中，左侧是摘要译文，右侧是图注；原图位置不变](docs/images/study-margins.png)

### 把图和当时的想法留在一起

两种模型的准确率都是 90%，为什么一个漏掉了全部正例？读图时就能把疑问记下来。从空白处拖框，写下评论，按 **Ctrl+J** 收录。整理笔记时，原图、页码和出处都在，点「回到出处」就能核对原文。

![研究笔记中的分类器对比图、原页出处及个人评论](docs/images/notebook.png)

### 按研究方向找回论文

按 **Ctrl+L** 进入文献库。轻译在本机根据题名、摘要、关键词和手动分类的样例推断主题。可以拖动文献改类，也可以勾选多篇一起移动。书桌可直接进入最近使用的分类。

![按分类分组的文献库，含多选整理、全文检索、阅读进度和收藏](docs/images/library.png)

### 在别的应用里也能查词

在浏览器或其他阅读器里选中文字，点划词工具栏即可查译。无法选字时，按 **F8** 用本地英文 OCR 框选。常见科研术语可查本地释义，遇到公式可按需转成 LaTeX。

![轻译科研术语速查示例，precision 在分类、计算和测量中的含义](docs/images/term.png)

<details>
<summary>更多阅读方式 · 中英并排、暗色阅读</summary>

![中英文逐段对照，右侧核查数值和引用](docs/images/parallel.png)

![深色主题下的段落阅读](docs/images/night.png)

</details>

## 下载安装

适用于 Windows 10 1809 及以上版本的 x64 系统。源码版本为 **2.4.4**。已有的 1.4.0 安装包不含上面的论文研读功能。需要这些功能时，请先按下方说明从源码启动。

**数据与联网。** 读原文、分类、做笔记可以在本机完成。在线翻译、精校和提问需要配置自己的兼容服务。相关文字会发送给所选服务。使用公式识别前请检查是否开启了截图发送。按 **F1** 可查看内置手册。

## 从源码启动

需要 Windows x64、Git、Windows PowerShell 5.1 和 .NET 8 SDK。使用 [global.json](global.json) 匹配 8.0.4xx，验证版本为 8.0.425。下文在 PowerShell 执行。已有工作副本可直接切到仓库根目录，跳到第二步。

### 1. 克隆

把 `LT_REPO` 环境变量设为本仓库的本地绝对路径或远端 URL。在新的父目录中执行以下命令。

```powershell
git clone --no-local --branch main "$env:LT_REPO" LightTranslate
Set-Location .\LightTranslate
dotnet --version
```

### 2. 构建与验证

默认从 NuGet.org 还原。网络受限时，可将 `LT_FEED` 设为已备齐全部锁定包的本地 NuGet 源目录。两种情况共用同一组命令。`LT_REPO` 和 `LT_FEED` 只在这些命令中使用。

```powershell
$sourceArgs = @()
if ($env:LT_FEED) { $sourceArgs = @('-PackageSource', $env:LT_FEED) }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 @sourceArgs
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\check-repository.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\check-format.ps1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\test-reading-workflow.ps1 @sourceArgs
```

每条命令应返回 0。构建脚本还原解决方案、编译 Release 并运行两个单元测试项目。窗口检查单独构建 WPF 测试程序，使用本地模拟服务，要求已登录的桌面会话。运行时可能短暂出现测试窗口。

格式检查以清理前的逐文件数量为上限，严格检查仍有存量问题。新增文件的上限为零。依赖锁定和其他检查见[贡献指南](CONTRIBUTING.md)。

### 3. 离线试读

```powershell
.\src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.exe --offline --margins tests\assets\paper-margins.pdf
```

应出现三页教学论文。点摘要、跨行拖选、向下滚动并试着框选图表。离线入口不加载已保存的翻译密钥，不注册全局划词。关闭演示窗口即可退出。

需要完整版时，在完成构建后运行 [run-app.ps1](scripts/run-app.ps1)。它会读取当前账户的实际设置、文献库并注册快捷键，已运行轻译时会唤起原实例。退出请使用托盘菜单。打包步骤见[发布说明](docs/release.md)。

## 常见问题

- **看不到页边译注。** 如果工具栏显示“关联原件”，请先选择内容一致的本地 PDF，按 Ctrl+S 记住新位置，再用 Ctrl+Shift+T 切换。Markdown 或未关联的研读存档无法显示原页。详见[阅读指南](docs/reading-workspace.md)。
- **换电脑后读不到旧存档。** 文献库、研读文件和凭据使用 Windows 当前用户保护。迁移前请在原账户导出需要的笔记和译文，并保留原始 PDF。仅复制程序目录或加密文件不保证可以恢复。
- **还原失败。** 先检查 SDK 是否为 8.0.4xx，再核对包源和证书。如锁文件不匹配，核实是否有未经审查的依赖变更。不要直接删除锁文件。
- **OCR 读不出中文。** 随包 Tesseract 数据为英文。扫描页与旋转页也可能无法直接选字，可以保留截图做笔记。

## 开发入口

| 位置 | 职责 |
| --- | --- |
| [App](src/LightTranslate.App/App.xaml.cs) | 启动、桌面窗口、阅读器、托盘及快捷键 |
| [Core](src/LightTranslate.Core) | 文本、文档、阅读和取词规则 |
| [Infrastructure](src/LightTranslate.Infrastructure) | PDF、OCR、网络、系统互操作及本机存储 |
| [tests](tests) | 单元测试、离线窗口验证、夹具 |
| [scripts](scripts) 与 [packaging](packaging) | 构建、检查、手工测试和 Windows 安装程序 |
| [assets](assets) | OCR 模型、示例、品牌原稿与第三方许可 |

参阅[架构](docs/architecture.md)、[贡献指南](CONTRIBUTING.md)、[已知限制](docs/known-issues.md)和[安全说明](SECURITY.md)。

项目沿用 [MIT 许可](LICENSE)。随附模型、字体及其他第三方组件适用各自的[许可声明](THIRD_PARTY_NOTICES.md)。
