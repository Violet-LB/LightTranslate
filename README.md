# 轻译 · LightTranslate

轻译是一款 Windows 论文阅读和翻译工具。读双栏 PDF 时，可以在原文两侧对照译文，把段落、图表和自己的评论一起收进研究笔记。它也支持全局划词、英文 OCR、生词本和文档翻译。

![轻译在双栏教学论文两侧显示摘要和图注](docs/images/study-margins.png)

*图中论文、批注和译文均为离线教学示例。*

## 使用安装包

适用于 Windows 10 1809 或更高版本的 x64 系统。先保存工作并退出托盘里的旧版。如已取得维护者提供的安装包，请核对随包 SHA-256，再运行对应版本的安装程序。2.4.4 的文件名为 `LightTranslate-Setup-2.4.4-x64.exe`。本仓库不存放安装包。没有安装包时可从源码运行。

首次使用建议打开一份本地 PDF。按 F1 查看手册，按 Ctrl+L 进入文献库。阅读、分类和笔记可在本机完成。翻译需要在设置中添加兼容 Chat Completions 的服务地址、模型名和自己的 API Key。可分别指定公式转换与精校配置。详见[配置与数据边界](docs/configuration.md)。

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
