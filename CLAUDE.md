# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## 项目概览

轻译（LightTranslate）是面向 Windows 10/11 x64 的划词与 OCR 翻译工具：全局划词或框选
屏幕区域 → 本地 OCR（如需要）→ 调用 OpenAI Chat Completions 兼容服务（默认 DeepSeek）
→ 在鼠标附近显示翻译卡片。产品界面、文档、提交信息与用户可见文案全部使用简体中文，
新增内容应保持一致。

代码注释稀疏，函数签名单行折行（每行都很短）是本仓库的既有风格；改动时沿用周围写法，
不要在无关处重排格式。

## 常用命令

构建、测试、运行一律通过 `scripts/` 脚本，脚本会优先使用仓库内 `.dotnet\dotnet.exe`，
并把 `DOTNET_CLI_HOME`、`NUGET_PACKAGES`、`APPDATA`、`LOCALAPPDATA` 指向仓库内目录
（`.cli-home\`、`.nuget\packages\`），实现离线还原。

```powershell
# Restore + Release 构建 + 全部测试（任一步失败返回非零）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1

# 运行当前产品构建（可附带诊断输出路径）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run-app.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run-app.ps1 -DiagnosticsPath .\artifacts\diag.jsonl

# 生成自包含 EXE 安装包（需先 bootstrap-inno-setup.ps1）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-inno-setup.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

跑单个测试或单个项目时，直接调用本地 SDK，并保持与脚本相同的包目录，否则还原会走
不同的 `NUGET_PACKAGES`：

```powershell
$env:NUGET_PACKAGES = Join-Path $PWD '.nuget\packages'
.\.dotnet\dotnet.exe test .\tests\LightTranslate.Core.Tests `
  --filter "FullyQualifiedName~WindowPlacementCalculatorTests"
```

`TreatWarningsAsErrors=true`：任何编译警告都会让构建失败。

### 版本号

`src/LightTranslate.App/LightTranslate.App.csproj` 的 `<VersionPrefix>` 是**唯一真源**。
`scripts/build-release.ps1` 从这里读取版本号，并把它传给 restore/build/test/publish 四个
阶段；它不接受与 csproj 不一致的 `-Version`（会直接抛错，且在删除任何产物之前）。
`packaging/LightTranslate.iss` 不再自带兜底版本号，缺少 `-DAppVersion` 时直接编译失败。

发版只需改 csproj 里的 `VersionPrefix`，再跑 `build-release.ps1`。`app.manifest` 的
`assemblyIdentity` 版本由发布脚本校验一致性，不一致会中止发布。

### 人工回归脚本

自动化测试不覆盖真实桌面输入。以下脚本会真实驱动鼠标/键盘并写 `artifacts/*.jsonl`
诊断（只记录事件名、字符数、捕获方式，不记录选中文字或译文）：

- `test-selection-integration.ps1` — 记事本真实拖选到翻译卡片
- `test-foxit-selection.ps1` — Foxit PDF Editor 拖选/双击（`-Gesture DoubleClick`）
- `test-ocr-overlay.ps1` — 真实发送 `F8` 并框选空白测试面
- `test-installer.ps1` — 静默安装、启动、卸载、清理校验

## 架构

依赖方向固定为 `App -> Infrastructure -> Core`，`App -> Core`。`Core` 不得引入 Windows
UI、网络或互操作；`Infrastructure` 不引用 WPF。

- **`LightTranslate.Core`** — 纯逻辑：文本规则（`SelectionTextPolicy`、
  `TranslationModeDetector`）、进程禁用策略（`SelectionAppPolicy`）、手势识别
  （`SelectionGestureTracker`）、剪贴板恢复守卫、几何计算、OCR 文本清洗、快捷键解析、
  生词本领域模型与异常分类。
- **`LightTranslate.Infrastructure`** — 输入钩子、选区读取、翻译客户端、OCR 引擎、
  设置与凭据、生词本持久化。
- **`LightTranslate.App`** — WPF 窗口、托盘、组合根与生命周期。
- **`tests`** — `Core.Tests`（net8.0，无 WPF）与 `Infrastructure.Tests`。

### 组合根与生命周期

`App.xaml.cs` 是唯一的组合根：加载设置快照 → 建 `HttpClient`（30s 超时）与翻译服务 →
OCR 服务 → `SelectionTranslationController` → `OcrCaptureController` → 托盘 → 注册全局
快捷键。设置保存后 `OnSettingsSaved` 就地把新快照推给各组件（不重启）；若新快捷键注册
失败，会回滚到上一个可用快捷键并重新持久化。

`ShutdownMode="OnExplicitShutdown"`：关闭窗口不退出，只有托盘“退出轻译”走
`ExitApplication()`。

### 两条翻译入口

1. **划词**：`SelectionTranslationController` 持有鼠标/`Esc` 钩子、前台窗口监听、划词
   图标窗与翻译卡片窗。它把 `SelectionCaptureService` 的捕获结果交给翻译服务，管理请求
   版本号与取消（新选区、`Esc`、切到禁用应用、暂停都会让旧请求失效）。
2. **OCR**：`OcrCaptureController` 负责框选→截图→识别，然后把清洗后的文字交回
   `SelectionTranslationController`，复用长度限制、翻译请求、卡片与错误处理。

两条路径共用同一套卡片：正常情况下复用同一张**活动卡**，用户把它**钉住**后控制器另开一张
新卡，因此屏幕上可以同时存在一张活动卡与至多 5 张钉住卡（顺序与上限规则见
`LightTranslate.Core` 的 `CardPinPolicy`）。钉住状态与卡片位置都不落盘，仅本次会话有效；
翻译卡片的**大小**可以在设置页开启「记住翻译卡片的尺寸」后落盘（`settings.json` 的
`cardSize`，全局一份，只记大小不记位置）。

### 主题

`Themes/Light.xaml` 与 `Themes/Dark.xaml` 定义**同一组**令牌键（各 40 个），XAML 中一律
用 `DynamicResource` 引用；`ThemeManager` 通过替换应用级合并字典实现运行时换肤。新增
颜色时必须同时补进两个字典，否则深色模式会静默回退。托盘菜单外观由
`TrayIconService.SetTheme` 单独处理，不在 XAML 令牌范围内。

## 影响设计的关键约束

这些约束来自真实故障排查，改动相关代码前务必先看 `docs/development-status.md` 与
`docs/selection-capture.md` 中的历史记录。

- **UI Automation 只用于 Chrome 和 Edge。** Foxit PDF Editor、Obsidian、Office、记事本
  等一律走安全剪贴板回退——Foxit 的可访问性提供程序会导致其 `Application Hang`。
  不要为了“统一实现”给其他程序加回 UI Automation。
- **终端类进程永不模拟 `Ctrl+C`。** cmd、PowerShell、pwsh、Windows Terminal、Conhost、
  OpenConsole 保留在推荐禁用名单中，`SelectionAppPolicy` 会阻止其进入剪贴板回退。
- **钩子运行在独立消息线程**，原生回调只投递轻量事件后立即返回。不要把钩子装回 WPF
  界面线程。
- **捕获只在拖选或系统级双击选词后触发。** 普通单击不得触发 UI Automation 或模拟复制；
  释放点前台窗口需前后校验一致。从轻译自己的窗口内按下的整段交互归属轻译，即使松开点
  在窗口外。
- **剪贴板快照必须可安全恢复。** 只克隆可安全复制的格式；单个格式抛
  `OutOfMemoryException`（延迟渲染源已退出）视为不可克隆。序列号再次变化说明用户或
  其他程序写入新内容，绝不恢复旧快照覆盖。Foxit 是已验证的例外（多阶段写入，需等稳定）。
- **隐私边界**：只有用户主动触发后才发送选中文字；OCR 截图只存在于内存且不写入磁盘；
  「发送截图给视觉模型」**默认开启**，截图只在用户点击「转 LaTeX」时发送，关闭该开关可让
  截图完全不离开本机（截图字节根本不会被复制）；旧设置文件里显式保存过的 `false` 不会被
  升级翻转；不保存翻译历史、无遥测；API Key 用 DPAPI CurrentUser 加密写入 `credentials.dat`，
  `settings.json` 不含 Key；翻译地址默认强制 HTTPS，仅 loopback 允许 HTTP（为自动化测试）。

## 数据与产物位置

- `%LocalAppData%\LightTranslate\settings.json` — 普通设置与多套模型配置元数据
- `%LocalAppData%\LightTranslate\credentials.dat` — DPAPI 加密的多套 API Key
- `%LocalAppData%\LightTranslate\vocabulary.json` — 本地生词本
- `.dotnet\`、`.nuget\`、`.tools\`、`.cli-home\`、`artifacts\` — 本地运行时/依赖/产物，
  均在 `.gitignore` 中，可离线重建
- `assets/tessdata/eng.traineddata` — 随包 Tesseract 英文模型（纳入版本控制）
- `WindFalcon/` — 外部 AI 工具留下的索引与调研文档，不是产品代码

## 文档约定

`docs/development-status.md` 是逐版本累积的开发状态流水账；每个阶段完成后按既有格式追加
一节（做了什么、Release 构建结果、测试通过数、以及**哪些项目尚未人工验证**）。诚实标注
未验证项是本仓库的既定做法，不要省略。其余文档按主题分工：`architecture.md`（依赖方向与
运行结构）、`selection-capture.md`、`translation-service.md`、`ocr.md`、`model-profiles.md`、
`vocabulary.md`、`release.md`。发布流程与产物说明见 `docs/release.md`。

自动化测试**不得访问真实 DeepSeek**——翻译链路测试使用本机 TCP 假 HTTP 服务；真实在线
连接只能由用户在设置页点“测试连接”验证。
