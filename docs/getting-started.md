# 安装、构建与常见问题

## Windows 安装

适用于 Windows 10 1809 及以上版本的 x64 系统。请在 [2.6.0 发行页](https://github.com/Violet-LB/LightTranslate/releases/tag/v2.6.0) 下载安装程序或免安装 ZIP，使用同名 SHA-256 文件核对哈希。程序未做代码签名，自带 .NET 桌面运行时，不需要单独安装 SDK。

升级前先保存笔记并从托盘退出旧版。请保留 PDF 原件与旧研读文件。2.6 可以打开旧档，含新标记或配图的档案需要 2.6 或更高版本。首次使用可查看[配置说明](configuration.md)，或按 F1 打开应用内手册。

免安装版请先完整解压到本地。双击 `Try-Margins.cmd` 可离线试写，`开始使用.html` 提供操作图解。需要使用已配置的翻译服务与文献库时，打开 `app\LightTranslate.exe`。

## 从源码启动

需要 Windows x64、Git、Windows PowerShell 5.1 和 .NET 8 SDK。使用 [global.json](../global.json) 匹配 8.0.4xx，验证版本为 8.0.425。下文在 PowerShell 执行。已有工作副本可直接切到仓库根目录，跳到第二步。

### 1. 克隆

在新的父目录中执行以下命令。默认使用公开仓库，也可通过环境变量 `LT_REPO` 指定本地仓库。

```powershell
if (-not $env:LT_REPO) { $env:LT_REPO = "https://github.com/Violet-LB/LightTranslate.git" }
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

格式检查以清理前的逐文件数量为上限，严格检查仍有存量问题。新增文件的上限为零。依赖锁定和其他检查见[贡献指南](../CONTRIBUTING.md)。

### 3. 离线试读

在 2.6 的源码构建中，可直接打开带译文、可编辑圈画和公式的演示。

```powershell
.\src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.exe --offline --margin-example
```

要从一张未做笔记的原页开始，使用下面的入口。

```powershell
.\src\LightTranslate.App\bin\Release\net8.0-windows10.0.17763.0\LightTranslate.exe --offline --margins tests\assets\paper-margins.pdf
```

应出现三页教学论文。点摘要、跨行拖选、向下滚动并试着框选图表。离线入口不加载已保存的翻译密钥，不注册全局划词。关闭演示窗口即可退出。

免安装包中可双击 Try-Margins.cmd 打开带公式和圈画的示例，也能将一个 PDF 拖到这个入口上，直接打开该文件的页边视图。离线入口可手动保存笔记，不会调用在线翻译，也不启用常用文献库。

需要完整版时，在完成构建后运行 [run-app.ps1](../scripts/run-app.ps1)。它会读取当前账户的实际设置、文献库并注册快捷键，已运行轻译时会唤起原实例。退出请使用托盘菜单。打包步骤见[发布说明](release.md)。

## 常见问题

- **如何恢复页边译注？** 原件不可用时，点“页边译注”并选择内容一致的本地 PDF。原文件改名后，重新打开同一份 PDF 也可能自动找回进度。Markdown 没有 PDF 原页。详见[阅读指南](reading-workspace.md)。
- **换电脑后读不到旧存档。** 文献库、研读文件和凭据使用 Windows 当前用户保护。迁移前请在原账户导出需要的笔记和译文，并保留原始 PDF。仅复制程序目录或加密文件不保证可以恢复。
- **还原失败。** 先检查 SDK 是否为 8.0.4xx，再核对包源和证书。如锁文件不匹配，核实是否有未经审查的依赖变更。不要直接删除锁文件。
- **OCR 读不出中文。** 随包 Tesseract 数据为英文。扫描页与旋转页也可能无法直接选字，可以保留截图做笔记。

## 开发入口

| 位置 | 职责 |
| --- | --- |
| [App](../src/LightTranslate.App/App.xaml.cs) | 启动、桌面窗口、阅读器、托盘及快捷键 |
| [Core](../src/LightTranslate.Core) | 文本、文档、阅读和取词规则 |
| [Infrastructure](../src/LightTranslate.Infrastructure) | PDF、OCR、网络、系统互操作及本机存储 |
| [tests](../tests) | 单元测试、离线窗口验证、夹具 |
| [scripts](../scripts) 与 [packaging](../packaging) | 构建、检查、手工测试和 Windows 安装程序 |
| [assets](../assets) | OCR 模型、示例、品牌原稿与第三方许可 |

参阅[架构](architecture.md)、[贡献指南](../CONTRIBUTING.md)、[已知限制](known-issues.md)和[安全说明](../SECURITY.md)。

项目沿用 [MIT 许可](../LICENSE)。随附模型、字体及其他第三方组件适用各自的[许可声明](../THIRD_PARTY_NOTICES.md)。
