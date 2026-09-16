# 轻译（LightTranslate）

**在 Windows 上划词即译。** 选中一段英文松开鼠标，译文卡片就出现在光标旁边；框选一块屏幕区域，本地 OCR 识别后再交给大模型；框选一段公式，直接得到能粘进 Obsidian 的 LaTeX 源码。

面向 Windows 10 / 11 x64，翻译走任意 OpenAI Chat Completions 兼容服务（默认 DeepSeek）。

![划词翻译卡片](docs/images/translation-card.png)

---

## 它解决什么问题

现有的翻译工具大多要求你「先复制、再切窗口、再粘贴」。轻译把这三步压成一步——**选中就是翻译**，卡片出现在鼠标位置而不是另一个窗口里，读完点关闭就结束，不打断你正在读的那篇论文。

但在做这个工具的过程中，有三个问题是绕不开的，它们决定了今天代码长什么样。README 剩下的部分按这三个问题展开。

### 问题一：不是所有软件都能安全地读到选区

读取选中文字最直接的办法是模拟 `Ctrl+C`，但这会覆盖用户剪贴板里原有内容；另一种办法是问 UI Automation，但很多程序的可访问性提供程序实现得并不好。

轻译的做法是**按程序分流**，而不是找一条「统一实现」：

- **Chrome 和 Edge**（含内置 PDF 阅读器）走 UI Automation——这两个是真实场景反复验证过的。
- **其他程序**走安全剪贴板回退：先完整快照剪贴板，模拟复制，读完立刻恢复。快照只克隆可安全复制的格式；若某个格式在克隆时抛 `OutOfMemoryException`（延迟渲染的源程序已退出），就把它当作不可克隆整体跳过。如果在读完之后剪贴板序列号又变了，说明用户或其他程序写入了新内容，此时**绝不**用旧快照覆盖。
- **Foxit PDF Editor 是特例**。它的可访问性提供程序会导致 `Application Hang`，所以轻译对它既不调 UI Automation、也不能指望一次复制就成功——而是等它的多阶段写入稳定后再精确取词。
- **终端类进程（cmd、PowerShell、pwsh、Windows Terminal 等）永不模拟 `Ctrl+C`**，否则可能中断用户正在跑的命令。它们保留在推荐禁用名单里。

这条分流策略来自真实的故障排查，不是设计初期的假设。相关历史记录见 [`docs/selection-capture.md`](docs/selection-capture.md)。

另外，捕获**只在拖选或系统级双击选词之后触发**——普通单击不会读取选区，启动程序也不会。全局输入钩子跑在独立消息线程上，原生回调只投递轻量事件后立即返回，避免轻译内部读取变慢时阻塞其他软件。

![划词图标出现在选区旁](docs/images/selection-icon.png)

### 问题二：屏幕上有些字，本来就不是文字

扫描版 PDF、图片里的公式、截图里的报错信息——这些内容没有可读取的文本层，划词无从下手。

所以轻译提供第二条入口：**框选屏幕区域 → 本地 OCR → 翻译**。按下默认的 `F8`，框选任意区域，识别出的文字会走与划词完全相同的翻译链路（同一张卡片、同样的长度限制、同样的错误处理）。

OCR 优先使用 `Windows.Media.Ocr`；当它不可用时自动回退到随应用打包的 **Tesseract 5** 英文模型——模型随安装包提供，不会在你第一次使用时才联网下载。

![OCR 框选翻译](docs/images/ocr-selection.png)

### 问题三：译文里的公式，粘贴过去就废了

把一段带公式的内容翻译成中文，最麻烦的不是翻译本身，而是公式：OCR 认出来的 `D(x)` 和 `\frac{}{}` 混在译文里，粘进 Markdown 编辑器后完全无法渲染。

轻译的做法是在卡片上放一个**「转 LaTeX」**按钮：把原文整理成「简体中文译文 + `$...$` 公式」的混排 Markdown，直接复制就能粘进 Obsidian、Typora 等编辑器。

为了让公式识别得更准，默认会把**当次框选的截图一并发给当前配置的翻译服务**（需要该模型支持图片输入）。同时送出的 OCR 文字只作旁证——当它不像正常英文散文时会被整个丢掉，避免模型照抄识别错误。

如果你不希望截图离开本机，在设置页关掉「发送截图给视觉模型」即可：此后只发送识别出的文字，**截图字节根本不会被复制**。

![OCR 框选公式识别 LaTeX 源码](docs/images/latex-conversion.png)

---

## 下载安装

到 [Releases](../../releases) 页面下载最新的 `LightTranslate-Setup-x.y.z-x64.exe` 直接运行。

安装包是**自包含**产物，已包含 .NET 8 运行时和 Tesseract 模型，目标电脑无需另行安装任何依赖。

> **当前安装包尚未使用生产代码签名证书。** Windows SmartScreen 可能会显示「未知发布者」提示；大范围分发前应完成可信代码签名。每个 Release 都附带 `.sha256` 校验文件，可用 `certutil -hashfile <文件> SHA256` 核对。

## 首次配置

首次启动可以填写 API Key，也可以选择「稍后设置」先进托盘。默认配置指向 DeepSeek：

| 项目 | 默认值 |
| --- | --- |
| Base URL | `https://api.deepseek.com` |
| Model | `deepseek-v4-flash` |
| 思考模式 | 关闭 |
| 思考等级 | 服务默认（不发送） |
| 流式响应 | 启用 |

翻译服务支持保存**多套独立配置**，每套包含名称、API Key、Base URL、模型名、思考模式和思考等级，可在设置页下拉切换、新建与删除。API Key 全部由 Windows DPAPI（CurrentUser 范围）加密写入 `credentials.dat`，`settings.json` 中不含任何 Key。

> 翻译地址默认强制 HTTPS，仅 loopback 允许 HTTP（供自动化测试使用）。

## 功能概览

**划词翻译** —— 拖选或双击选词后，译文卡片出现在鼠标释放点旁。较长内容支持流式输出、取消和重试。

**OCR 框选** —— 默认快捷键 `F8`，可在设置页改为 `F1`–`F11` 中任意功能键。若按键已被其他程序占用，轻译会保留原快捷键并给出明确提示。

**单词与短语** —— 较短的词自动带入中文释义、词性和读音；短语带入译文。可一键加入本地生词本。

**生词本** —— 卡片底部有默认折叠为单行的紧凑抽屉，展开后可拖动分隔条调整译文与生词本的相对高度。完整生词本支持搜索、修改和删除，数据只保存在 `%LocalAppData%\LightTranslate\vocabulary.json`。

**应用禁用名单** —— 设置页可按进程名维护，内置 Windows Terminal、cmd、PowerShell、pwsh 的推荐值。软件列表会从开始菜单快捷方式、Windows App Paths 和已安装程序信息中生成，菜单显示程序名称及实际进程名，选中即加入名单。

**卡片操作** —— 卡片可按住页头拖动，也可拖动四边四角调整大小。钉住后控制器会另开一张新卡，因此屏幕上可同时存在一张活动卡和至多 5 张钉住卡。开启「记住翻译卡片的尺寸」后，拖出来的大小会落盘保留（只记大小不记位置，全局共用一份）。

**主题** —— 浅色与深色两套主题共享同一组设计令牌，可在运行时切换，也可跟随系统。

**托盘常驻** —— 关闭窗口不退出，双击托盘图标打开设置。支持开机自动启动。

## 隐私边界

这一节写清楚，因为翻译工具天然经手你的屏幕内容。

- 选中文字**只在用户主动触发后**才发送到你配置的翻译服务。
- OCR 截图**只存在于内存**，不写入磁盘。
- 「发送截图给视觉模型」**默认开启**，但截图只在点击「转 LaTeX」时才会发送。关闭该开关后截图完全不离开本机。
- 旧设置文件中显式保存过的 `false` 不会被升级翻转——不替用户改主意。
- **不保存翻译历史，不含遥测。** 生词本只存本机，不上传。
- API Key 由 DPAPI 加密，明文不落盘。

## 系统要求

- Windows 10 或 Windows 11，x64
- 安装包无需预装运行时；从源码构建需要 .NET 8 SDK

## 从源码构建

```powershell
# Restore + Release 构建 + 全部测试（任一步失败返回非零）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

脚本优先使用仓库内 `.dotnet\dotnet.exe`，并把 `DOTNET_CLI_HOME`、`NUGET_PACKAGES`、`APPDATA`、`LOCALAPPDATA` 指向仓库内目录，实现离线还原。

运行当前构建（可附带诊断输出路径）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run-app.ps1
```

生成自包含 EXE 安装包（需先 bootstrap Inno Setup）：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-inno-setup.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

产物与 SHA-256 文件生成到 `artifacts\installer`。

版本号的**唯一真源**是 `src/LightTranslate.App/LightTranslate.App.csproj` 的 `<VersionPrefix>`；发布脚本从这里读取并校验，不接受与之不一致的 `-Version`。

> `TreatWarningsAsErrors=true`：任何编译警告都会让构建失败。

## 项目结构

依赖方向固定为 `App → Infrastructure → Core`，`App → Core`：

- **`LightTranslate.Core`** —— 纯逻辑，不引入 Windows UI、网络或互操作：文本规则、进程禁用策略、手势识别、剪贴板恢复守卫、几何计算、OCR 文本清洗、快捷键解析、生词本领域模型。
- **`LightTranslate.Infrastructure`** —— 输入钩子、选区读取、翻译客户端、OCR 引擎、设置与凭据、生词本持久化。不引用 WPF。
- **`LightTranslate.App`** —— WPF 窗口、托盘、组合根与生命周期。
- **`tests`** —— `Core.Tests`（net8.0，无 WPF）与 `Infrastructure.Tests`。

## 测试与已完成的验证

当前测试套件 **296 个测试全部通过**（Core 169 + Infrastructure 127）。

自动化测试**不覆盖真实桌面输入**，也不访问真实 DeepSeek——翻译链路测试使用本机 TCP 假 HTTP 服务。仓库提供几个人工回归脚本，会真实驱动鼠标/键盘并写入 `artifacts/*.jsonl` 诊断（只记录事件名、字符数、捕获方式，**不记录选中文字或译文**）：

| 脚本 | 覆盖场景 |
| --- | --- |
| `test-selection-integration.ps1` | 记事本真实拖选到翻译卡片 |
| `test-foxit-selection.ps1` | Foxit PDF Editor 拖选 / 双击 |
| `test-ocr-overlay.ps1` | 真实发送 `F8` 并框选测试面 |
| `test-installer.ps1` | 静默安装、启动、卸载、清理校验 |

**已真实验证**：Chrome、Edge 网页及内置 PDF 的选区链路；Foxit PDF Editor 的拖选与双击；OCR 框选与公式转 LaTeX；安装包静默安装/卸载全流程。

**尚需更多真实环境验证**：Office、Obsidian 等其他走剪贴板回退的程序；多显示器与高 DPI 混合缩放；长文本与网络异常下的卡片行为。逐版本的人工验证缺口记录在 [`docs/development-status.md`](docs/development-status.md)。

## 文档

| 文档 | 内容 |
| --- | --- |
| [`docs/architecture.md`](docs/architecture.md) | 依赖方向与运行结构 |
| [`docs/selection-capture.md`](docs/selection-capture.md) | 选区捕获策略与历史故障 |
| [`docs/translation-service.md`](docs/translation-service.md) | 翻译链路与模型配置 |
| [`docs/ocr.md`](docs/ocr.md) | OCR 引擎选择与文本清洗 |
| [`docs/model-profiles.md`](docs/model-profiles.md) | 多套模型配置 |
| [`docs/vocabulary.md`](docs/vocabulary.md) | 生词本 |
| [`docs/release.md`](docs/release.md) | 发布流程、卸载与代码签名 |
| [`docs/development-status.md`](docs/development-status.md) | 逐版本开发状态流水账 |

## 第三方组件

内置 Tesseract .NET wrapper、Tesseract OCR、Leptonica 及 `tessdata_fast` 英文模型，均为 Apache 2.0 或 BSD 2-Clause 许可。完整归属声明见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。

## 许可证

[MIT](LICENSE)
