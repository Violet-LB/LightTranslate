# 优化与功能路线图

本文是轻译的后续开发依据，基准版本 1.3.2。与 `development-status.md`（逐版本回顾流水账）
不同，本文是前瞻性的：按优先级列出待办，并标注每一项的可信度。

## 可信度标注约定

本文所有条目都经过源码核对，但核对强度不同，按下列标记区分：

| 标记 | 含义 |
|---|---|
| **实测** | 在本机真实运行/度量过，或有三方独立复核 |
| **静态核实** | 逐行读过源码，给出了具体触发路径，但未在真实运行中复现 |
| **推理未验证** | 基于框架语义或 .NET 源码推断，本机无法复现验证 |
| **已核查不成立** | 曾被提出、经对抗性核查后被推翻，列出以免重复返工 |

另外：**未在真实运行中验证过的结论不要当成已验证能力。** 本文第四节专门列出这类债务。

---

## 一、结论摘要

按优先级，本项目的技术问题可归为四类：

1. **P0 — 数据销毁：三个持久化文件共用同一个危险模式。** `settings.json`、
   `credentials.dat`、`vocabulary.json` 的读取失败（损坏或 IO 错误）全部被当作「没有数据」，
   而随后的任何一次写入都会把这份空数据覆盖回磁盘，**永久销毁原始文件**。三条路径都可由
   日常操作触发，且全程没有任何用户可见提示。这是本仓库最严重的问题，详见第二节。
2. **P1 — 一条可复现的并发缺陷与若干错误处理缺陷。** 划词捕获在 OCR 回退 `await` 之后
   漏了一次版本复查，会产生幽灵图标并关掉新卡片；此外存在错误分类丢失、误导性错误文案、
   不可重试的错误却提供「重新尝试」等问题。
3. **工程债务 — 没有 CI，版本号 5 处不一致，App 层 6664 行零自动化测试。**
   这些不直接产生 bug，但让上面每一条的修复都没有安全网。
4. **能力缺口 — 发布后零可观测性、全局钩子无自愈、产品主干（真实翻译服务兼容层）
   从未被端到端验证。** 这三项不是「功能少」，而是「已经做出来的部分无法被信任」。

一个贯穿性观察：**多个缺陷的放大器是「没有全局异常兜底 + 发布版不写任何日志」。**
全仓库没有 `DispatcherUnhandledException` / `AppDomain.UnhandledException` 处理器
（已 grep 确认），`TechnicalDiagnostics.Write` 只在设置了 `LIGHTTRANSLATE_DIAGNOSTICS_PATH`
时才写，而安装版永远不会设置它。因此任何一次静默失败，用户和开发者都拿不到任何现场。

---

## 二、P0：读取失败即视为空，随后写入即销毁（三个文件同一模式）

> **状态：1.3.3 已实现。** 见 `development-status.md` 的「1.3.3」一节。实现与本节原
> 计划的差异记录在 §2.5。

这是同一条设计缺陷在三个存储上的三次复制，应当作为一个问题整体修复。
`docs/development-status.md` 已记录过多轮「损坏回退」的加固（1.3.1 修的是剪贴板），
但回退策略本身是破坏性的——**回退到空、然后把空写回去**。

### 2.1 三条链路

| 文件 | 读取失败处理 | 销毁动作 | 标记 |
|---|---|---|---|
| `settings.json` | `UserSettingsRepository.cs:114-121` 捕获 `JsonException`/`IOException` 后返回 `new ApplicationSettings()`，与「文件不存在」不可区分 | 下次 `SaveAsync` 整份覆盖为默认值；且 `:75-85` 按当前 profile 集合剪除凭据，导致自定义配置的 API Key 一并丢失 | **静态核实** |
| `credentials.dat` | `DpapiApiKeyStore.cs:43-50` 把 `CryptographicException` 与 `IOException` 都折算成 `string.Empty`，与「用户没配 Key」不可区分 | `SaveAsync:86-90` 在 Key 集合为空时写出空载荷 → `DpapiApiKeyStore.cs:63-71` 执行 `File.Delete(_credentialPath)`，直接删除文件 | **静态核实** |
| `vocabulary.json` | `VocabularyBookRepository.cs:40-47` 捕获后 `return []` | `VocabularyBookService.cs:203-212` 把内存中的（空）列表整体写回，`File.Move(..., overwrite: true)` 覆盖原文件 | **静态核实** |

### 2.2 为什么严重

- **触发不需要用户误操作。** 托盘「划词翻译」开关会调用
  `PersistTraySettingAsync(_snapshot)`（`App.xaml.cs:241-252` → `:254-266`），把当前内存
  快照整份写回。也就是说：一次瞬时读取失败（杀软扫描、文件被占用、断电截断）之后，
  用户只要点一下托盘开关，`settings.json` 就会被默认值覆盖、`credentials.dat` 被删除。
- **损失不可逆且性质不同。** 设置丢失只是要重填；但生词本是用户逐条积累、无法从服务端
  重建的数据，API Key 丢了也恢复不回来（DPAPI 密文被 `File.Delete` 后无从恢复）。
- **全程无提示。** 三个 `catch` 都不写日志、不通知用户；`PersistTraySettingAsync` 只在
  自身抛异常时才弹提示，而这条路径是「成功执行」的。
- **`IsUsableEntry` 会借保存动作做静默清理**（`VocabularyBookService.cs:243-246`）：
  Id/Term/Meaning 为空的条目在加载时被过滤出内存，下次保存就从文件里一并消失。

### 2.3 放大器：三处写入都没有刷盘

三个存储都是「写临时文件 → 改名」模式，但都缺少 `FileStream` + `Flush(flushToDisk: true)`
或 `FileOptions.WriteThrough`：`UserSettingsRepository.cs:70-74`、`DpapiApiKeyStore.cs:81-85`、
`VocabularyBookRepository.cs:68-72`。数据只停在 OS 文件缓存里，而改名元数据可能先落盘——
掉电或硬复位可留下 0 字节/截断的正式文件，随后正好落进上面的销毁路径。**静态核实**。

### 2.4 修法（建议作为一次整体修复）

1. **区分「不存在」与「读取失败」。** 三个仓储的加载方法都改为返回可区分的结果
   （结果类型或状态标记），而不是把失败折叠成空值。
2. **失败时备份而非丢弃。** 解析失败的原文件改名为 `<name>.corrupt-<时间戳>` 保留。
3. **加载失败后禁止覆盖。** 进入只读/拒绝写入状态并给出可见提示，在用户确认前不写回。
4. **凭据只在显式清空时删除。** `WriteAsync` 的空载荷分支不再 `File.Delete`；
   只有用户在设置页主动清空全部 Key 时才删除文件。
5. **不要剪除孤儿凭据。** `SaveAsync` 保留 profile 集合之外的 Key，避免 profile 集合
   的瞬时收缩变成密钥的永久删除。
6. **写入刷盘后再改名**，并保持「先全部写临时副本 → 全部成功后一次提交」。

### 2.5 实施时的三处偏离（1.3.3）

1. **「禁止覆盖」改为区分为两种情况。** 解析失败（内容确实不可用）→ 先改名备份再允许
   写入；读取失败（文件被占用等，内容很可能完好）→ **不搬走文件**，本会话内拒绝一切
   写入。原计划只写了前者，但把「暂时读不出来」也当成损坏会搬走完好的文件。
2. **凭据不再删除，也不需要「显式清空才删除」这条规则。** 「没有任何 Key」用一份可解密
   的空文档就能表达，删除是不可逆且多余的一步，直接去掉比加条件更安全。
3. **仓储不再剪除孤儿凭据。** 原计划是「保留 profile 集合之外的 Key」，实现时发现更彻底
   的做法是让仓储完全信任调用方：设置窗口只提交当前配置的 Key，删除配置本身就已排除
   对应 Key，二次过滤只会制造静默删除的机会。
4. 另外在实现与审查过程中发现并修复了一条原计划未预见的残留：设置窗口用**重建后**的
   profile 列表构造 Key 字典，因此 recovered 之后从窗口保存会抹掉自定义配置的 Key。
   仓储现在会把加载阶段读到的 Key 并回待写字典。

---

## 三、P1：功能与正确性缺陷

> **状态：3.1、3.2、3.3 均已在 1.3.3 实现**（含「配置类错误提供打开设置入口」这一半）。
> **3.4 性能未做**，仍待处理。

### 3.1 划词捕获在 OCR 回退后漏了版本复查（可复现）

`SelectionTranslationController.cs:281-283` 在 `CaptureAsync` 之后复查了
`version != _operationVersion || !_isEnabled`（`:285-288`），但 `:290-299` 又
`await TryCaptureSelectionByOcrAsync(...)`（截图 + 本地 OCR，可能数百毫秒到数秒），
**这个 `await` 之后到写状态为止（`:301-343`）再没有任何版本复查**，于是旧捕获会覆盖
`_lastSelectionFingerprint`、`_currentSelection`、`_currentAnchor`，并 `Hide()` 卡片、
在旧位置重新弹出划词图标。

取消能否被观察到完全取决于 OCR 引擎内部的 token 检查，而 `TesseractOcrEngine.cs:70-71`
的最后一个检查在耗时的 `page.GetText()` **之前**——取消正好落在这里时结果仍以成功返回。
发版 EXE 无 MSIX 包身份，实际生效的正是 Tesseract。

对照同族代码可见这是遗漏而非设计：`OcrCaptureController.cs:75-78`、
`SelectionTranslationController.cs:488` 在各自的 `await` 之后都复查了 version。
**静态核实**，触发场景为 Foxit（唯一走 OCR 回退的应用）。

修法：在 `:295-299` 的 `await` 之后补一次同样的复查（或抽成局部函数，在每个
`await` 之后调用）；并在 `TesseractOcrEngine.cs:71` 的 `GetText()` 之后再补一次
`ThrowIfCancellationRequested()`。

### 3.2 OCR「未识别到英文」被误报为「OCR 引擎不可用」

`FallbackOcrService.cs:66-69` 的 Windows 分支用 `catch (Exception)` 吞掉一切，包括
`CreateResult`（`:56`）在识别成功但无英文时抛出的 `OcrException(NoEnglishText)`。
于是它被当成引擎故障 → 白跑一遍 Tesseract → 若 Tesseract 不可用，在 `:99-102`
抛出 `EngineUnavailable`，内层异常却是「未识别到英文文字」。

**同一个方法里 Tesseract 分支是对的**（`:86-88` 有 `catch (OcrException) { throw; }`），
Windows 分支缺的正是这三行。**静态核实**。

### 3.3 其他已确认的错误处理缺陷

| 问题 | 位置 | 说明 |
|---|---|---|
| 畸形 SSE 分片逃逸错误分类 | `SseContentReader.cs:125` / `OpenAiCompatibleTranslationService.cs:41-68` | **实测**：`InvalidDataException` 继承自 `SystemException` 而非 `IOException`（`[System.IO.IOException].IsAssignableFrom(...)` 返回 `False`），因此不被 catch 链捕获，穿透到通用 `catch(Exception)`，丢失 `InvalidResponse` 语义 |
| 保存流程跨三个存储非原子，且报错文案误导 | `MainWindow.xaml.cs:492-516` | 先写注册表 Run 键（`:492-499`）再 `SaveAsync`（`:500`），失败不回滚；而 settings/credentials 写入失败抛出的 `UnauthorizedAccessException` 被 `:509-512` 报成「无法修改开机启动设置」，指向错误原因 |
| 设置窗口整份覆盖，托盘改动被静默回退 | `MainWindow.xaml.cs:464-490` | 窗口以打开时的 `_snapshot` 为基线重建整份设置；窗口打开期间托盘改动的 `_snapshot` 没有推回窗口的路径，保存即丢失更新（last-writer-wins + 陈旧基线） |
| 不可重试的错误也显示「重新尝试」 | `SelectionTranslationController.cs:526-533` | 无条件 `canRetry: true`；而 `NotConfigured`/`Unauthorized`/`InvalidConfiguration` 重试必然同样失败。卡片上也没有任何通往设置页的入口（只能靠托盘右键） |
| 生词本保存失败显示英文异常原文 | `VocabularyBookWindow.xaml.cs:132-137` | 直接 `EditorStatusText.Text = exception.Message`，会显示含绝对路径的 .NET 英文消息；同一失败在卡片路径上是被映射成中文的（`SelectionTranslationController.cs:611-616`） |
| `null` 词条导致应用无法启动 | `VocabularyBookService.cs:243-246` | `IsUsableEntry` 直接解引用 `entry.Id`，`{"entries":[null]}` 会抛 `NullReferenceException` → `App.xaml.cs:103-111` 弹英文消息并退出。兄弟模块对此有防护（`UserSettingsRepository.cs:131`） |
| `WordResponseParser` 要求 `phonetic` 必填 | `WordResponseParser.cs:23, 72-75` | **实测**：模型省略或返回空串时整个释义判失败 → 触发一次不带 `response_format` 的重试 → 大概率仍失败。注意 `docs/translation-service.md:30-31` 与 `WordResponseParserTests.cs:37` 表明这是**有意设计**，但代价是一次白跑的请求 + 可能整次查询失败。若要改，让 phonetic 走 `GetOptionalString`（UI `TranslationCardWindow.xaml.cs:144` 本身能容忍空值），保留 word/senses 严格校验 |
| 流式响应中途 stall 会永久挂起 | `App.xaml.cs:23-26` + `SseContentReader.cs:33` | `HttpClient.Timeout` 配 `ResponseHeadersRead` 只覆盖到响应头；响应头到达后服务端停止发送且不关闭连接时，只有用户按 `Esc` 才能结束。已有 `TranslationFailureKind.Timeout` 可用 |

### 3.4 P2：性能

**流式翻译每个分块都重排整个分层窗口。** `TranslationCardWindow.ShowStreaming`
（`:103-108`）每次收到分块都调用 `RefreshPlacement()`（`:422-440`），后者无条件走
`WindowPlacementService.PlaceAndShow`——内部会改 `Width/Height`（`:62-63`）、换算并
重设 `Left/Top`（`:85-86`）、`SetWindowPos`（`:92`），再用
`Dispatcher.BeginInvoke(DispatcherPriority.Loaded)` **追加第二次** `SetWindowPos`（`:99-107`）。
而该窗口是 `AllowsTransparency="True"` 的分层窗口（`TranslationCardWindow.xaml:13`），
在 WPF 中只能软件渲染，且外层挂 `BlurRadius=24` 的 `DropShadowEffect`（`:236-242`），
另有 `:273-279`、`:358-364` 两处阴影。

即每个分块都固定付出「两次 SetWindowPos + 一次全量布局 + 一次整卡 CPU 软件模糊」，
与已知的 `SseContentReader` O(n²) 是两份独立开销。**静态核实**（未实测帧率）。

修法：流式期间不走 `PlaceAndShow`，仅 `ShowLoadingNear` 时定位一次；去掉第二次延迟
`SetWindowPos`；把外层 `DropShadowEffect` 换成预渲染九宫格阴影。

---

## 四、已核查不成立（不要重复返工）

以下条目曾被提出，经独立复核后被推翻或大幅降级，记录于此以免后续重复调查。

| 曾被提出的问题 | 核查结论 |
|---|---|
| 低层钩子回调里同步写盘会阻塞系统输入钩子链 | **不成立。** 钩子线程上零磁盘 I/O（已 grep 确认 `Input/` 与 `Interop/` 下无任何 `File.`/`StreamWriter`/`Trace.`）。`LowLevelHookHost.Post`（`:74-95`）把事件投递到 `Start()` 时捕获的 UI 线程；`TechnicalDiagnostics` 的全部调用点都在 App 层。真实情况是**设置诊断变量时同步写盘阻塞 WPF UI 线程**，且生产环境该变量未设、`Write` 早返回。附带修正：回调并非「只做 PtrToStructure」，按键时会额外做 `WindowFromPoint` + `GetWindowThreadProcessId`（`LowLevelMouseHook.cs:55-56, 88-91`），仍为微秒级且无 I/O |
| 点管理员程序会因 `Process.ProcessName` 抛 `Win32Exception` 崩溃 | **可达性不成立，但缺口应保留。** 本机实测普通权限读取 SYSTEM 进程 `winlogon` 的 `ProcessName` 成功；更决定性的依据是 .NET 8 源码——`ProcessName` 本地路径走的是**失败即 return null** 的 `Interop.Kernel32.GetProcessName`，会抛 `Win32Exception` 的 `ProcessManager.OpenProcess` 分支不在该调用序列上，**按设计就不会抛**。但 `WindowProcessService.cs:30-42` 确实未捕获 `Win32Exception`，且全仓无全局异常兜底 → 一旦逃出即进程直接退出。属于「引信不在当前位置」：若日后把 `:33` 换成需要句柄的成员（`MainModule`/`StartTime`/`PriorityClass`），用户 Alt-Tab 切进提权窗口就会崩。**建议补 catch，但按「当前无已证实可达路径」定级** |
| 托盘快速连续切换划词会导致两次保存交错 | **不成立。** 两次调用都源自同一个 WPF dispatcher 线程；`SaveAsync` 无 `ConfigureAwait(false)`，`await` 续体以 `Normal(9)` 优先级回投，而托盘点击是 `Input(5)` 级输入消息，`Normal` 更高 → 第一次的 `File.Move` 必定先于第二次点击处理执行。临界区（`:65-74`）只是一次几 KB 的缓存异步写 + 一次 rename，而重新打开托盘菜单完成第二次切换最快也要 250–400 ms，量级差两个数量级。**但由此暴露了两个真实问题**：① 保存失败时内存快照不回滚（`App.xaml.cs:241-252` 先改 `_snapshot` 再保存），下次启动表现为「开关自己变回去」；② fire-and-forget 在退出时没有 flush（`ExitApplication` → `OnExit`），极端情况下最后一次切换会丢。另有一条真实可达的跨进程路径：`SingleInstanceCoordinator.cs:7-8` 用的是 `Local\` 前缀（会话内互斥体，不跨会话），同用户的两个 Windows 会话各跑一个实例时会共用同一个 `.tmp` 并互相覆盖 |
| 设置窗口 UI 线程同步扫描开始菜单导致秒级卡顿 | **机制错误，严重度降级为 LOW。** 代码路径属实（`App.xaml.cs:169` 把无缓存的 `Discover()` 作为构造实参在 UI 线程同步求值），但两个说法被三个独立视角实测推翻：① `WScript.Shell` 是**进程内** COM 服务器（`wshom.ocx`，`InprocServer32`，无 `LocalServer32`），不存在「每个快捷方式激活一个进程外 COM 服务器」；② 实测总耗时约 **325 ms**（141 个快捷方式约 193 ms + 注册表/PE 版本读取约 132 ms），不是秒级。真实症状是「设置窗口晚出现几百毫秒」，且在开始菜单快捷方式极多的机器上才会接近一秒。另注：窗口仍可见时 `App.xaml.cs:148-152` 会 `Activate()` 提前返回，不触发扫描 |

另有 10 条补扫条目在反驳阶段被淘汰（如「诊断写入含 exception.Message 违反隐私承诺」、
「OCR 截图峰值内存数百 MB」、「30 秒超时丢弃已流式译文」等），均已核查不成立，此处不展开。

---

## 五、工程基础

| 项 | 现状 | 建议 |
|---|---|---|
| CI | **完全没有**（无 `.github/`）。92 个测试方法 / 约 160 个用例只靠人记得跑 `build.ps1` | 加一个 `windows-latest` 上跑 `scripts/build.ps1` 的 workflow。当前性价比最高的一件事 |
| 版本号 | **5 处并存且互相矛盾**：`LightTranslate.App.csproj:47` = `1.3.2`、`packaging/LightTranslate.iss:2` = `1.3.1`、`build-release.ps1:4` 默认 `1.2.3`、`test-installer.ps1:20` 默认 `1.2.3`、`app.manifest:3` = `1.0.4.0` | csproj 作为唯一真源，脚本读取并校验一致性 |
| 发布版本传递 | `build-release.ps1` 只在 `publish` 阶段传 `-p:Version`（`:127`），build/test 阶段不传 | 三阶段统一传；直接跑默认参数会产出版本号错乱的安装包 |
| 静态分析 | `TreatWarningsAsErrors=true` 已开，但无 `.editorconfig`、未设 `AnalysisLevel`/`EnableNETAnalyzers` | 补上；建议单独一个 commit 处理暴露出的警告，不要与功能混提 |
| 覆盖率 | 两个测试项目都引用了 `coverlet.collector`，但 `build.ps1:30` 从未带 `--collect` | 加参数并记录基线 |
| 本地 SDK | `global.json` 钉 `8.0.400`，脚本会回退系统 `dotnet`；仓库内 `.dotnet`（8.0.423）是 gitignore 的，clone 后不存在 | 补一个 `dotnet-install` 引导脚本，或改用系统 SDK 并如实修改 README |
| 打包 | `LightTranslate.iss` 依赖 `CloseApplications=yes`，但轻译是无可见主窗口的托盘程序，Inno 通常关不掉它；`test-installer.ps1:178` 的人工 `Get-Process` 检查印证了这点 | 安装器自己检测并结束运行中的实例 |
| 供应链 | `bootstrap-inno-setup.ps1:22-30` 校验 Authenticode 签名者，但**未固定 SHA-256**（`:32-34` 只打印不比对） | 固定哈希 |
| 隐含依赖 | 4 个 python 脚本（图标、测试 PDF、OCR 测试图）无 `requirements.txt`，未在 README 记录；且硬编码 `C:\Windows\Fonts\...` | 补 `requirements.txt` 并在文档记录 |

---

## 六、架构优化

### 6.1 把纯逻辑从 code-behind 里挖出来（最重要的架构债）

现状：`Core` 844 行（7%）、`Infrastructure` 4117 行（35%）、`App` **6664 行（57%）**，
而 App 层**零自动化测试**。近 1500 行的 `TranslationCardWindow`（760 XAML + 733 后置代码）
混了 7 类职责，其中至少三类是纯几何/状态机、完全可测：

- `ResizeFromEdge`（`:507-553`）四边四角缩放数学
- `SetVocabularyPanelExpanded`（`:555-631`）展开/折叠高度状态机
- `EnableResizingAfterLayout`（`:352-387`）、`UpdateCollapsedHeightForOuterResize`（`:633-646`）

仓库里已有正确示范：`WindowPlacementCalculator` 就在 `Core/Geometry` 且有测试。按同样
方式抽出后，翻译卡片的尺寸行为就能进 `dotnet test`——而这块恰恰是历史上出 bug 最多的
地方（1.2.1 专门修过一次分栏高度恢复）。同理 `MainWindow.xaml.cs:546-596` 的
`ValidateProfiles`（BaseUrl 合法性、重名、长度限制）也是纯逻辑。

### 6.2 消除 P/Invoke 与 DPI 逻辑的重复

`MonitorInfo`/`GetMonitorInfo`/`GetDpiForMonitor`/`SetWindowPos` 的声明与 DPI 探测回退
逻辑在 `WindowPlacementService.cs`、`DisplayMonitorService.cs`、
`ScreenSelectionOverlayWindow.cs` 里各写了一遍。`GetCursorPos` 在
`ScreenRegionSelector.cs:139-144` 声明，而 `OcrCaptureController.cs:179-183` 改用
`System.Windows.Forms.Cursor.Position`——同一概念两种实现。建议抽一个
`NativeInterop`/`MonitorDpiService`。

值得注意的是 1.3.2 正在做的跨显示器 DPI 修复（`WindowPlacementService` 的
`ApplyPhysicalRect` + 两次 `SetWindowPos`）本身就是这种重复的产物：同样的「再断言一次
物理矩形」逻辑不得不在 `PlaceAndShow` 和 `SelectionIconWindow` 的 `WM_DPICHANGED`
处理里各写一份。

### 6.3 抽象放置不对称

`IOcrService` 在 `Core`，而 `ITranslationService` 在 `Infrastructure`——但翻译的领域类型
（`TranslationResult`、`TranslationException`、`TranslationFailureKind`、`WordDefinition`）
全在 `Core`。即 Core 定义了翻译领域模型却没定义自己的端口，任何想消费翻译能力的代码都
必须依赖 Infrastructure。按 OCR 的既有模式把 `ITranslationService` 上移即可。

### 6.4 收尾一致性

- `SelectionTranslationController.Dispose` 只退订了 `_vocabularyBook.Changed`，
  其余 8 个事件订阅未显式退订（`:72-83` 订阅，`:158-167` 释放）
- `BeginOperation`（`:634-641`）每次新建 CTS 但成功路径不 `Dispose`；
  对照 `OcrCaptureController.FinishOperation`（`:167-177`）会显式释放
- `OcrCaptureController` 与 `SelectionTranslationController` 共用 `IOcrService`，
  但由 `OcrCaptureController.Dispose` 释放（`:134-147`），所有权含糊
- 托盘菜单（`TrayIconService.cs`）与 OCR 覆盖层（`ScreenSelectionOverlayWindow.cs:66-85`）
  用 `Color.FromArgb(...)` 手工配色，未走主题令牌，形成两套并行主题色源
  （注：XAML 与 C# 中的十六进制色值已全部收敛，这两处是漏网的数值形式）

---

## 七、新功能与能力缺口

### 7.1 优先补的能力缺口（不是「功能少」，而是「已做的无法被信任」）

**① 发布后可观测性为零（建议最高优先）**

安装版运行期间不写任何日志（`TechnicalDiagnostics.cs:11-16` 只在环境变量存在时写，
而只有 `run-app.ps1` 与三个 `test-*.ps1` 设置它）；没有全局异常兜底；界面里看不到
自己的版本号；没有检查新版本的通道。

结果是用户报「开关自己变回去了」「生词本空了」时，开发者手上没有任何可核对的信息——
这正是第二节那三条数据销毁路径至今未被发现的直接原因。

建议：始终开启的低噪声本地滚动日志（含版本号 + OS + 异常栈，**绝不写入选中文字或译文**）；
注册 `DispatcherUnhandledException`/`AppDomain.UnhandledException` 写盘并打「上次异常退出」
标记；设置页加「关于（版本 + 构建时间）」与「导出诊断信息」；补一个手动可用的版本检查入口。

**② 全局钩子与快捷键没有生命周期管理**

钩子只在 `SelectionTranslationController.Start()`（`:89-101`）装一次，`SetEnabled` 只改一个
bool（`:103-110`）；`LowLevelHookHost` 没有健康检查也没有重装逻辑，消息循环退出时只是解钩
（`:181-191`），宿主永远不知道钩子已不在。Windows 会在低级钩子回调超时后**静默移除**钩子
且不通知应用。全仓没有订阅 `SessionSwitch`/`PowerModeChanged`/`DisplaySettingsChanged`
（唯一订阅是 `ThemeManager.cs:89` 的 `UserPreferenceChanged`）。症状是「划词突然不灵了，
重启才好」——而这类长稳问题恰好不会在本机短时人工回归里出现。

建议：钩子线程定时 ping 或宿主在长时间收不到事件时判定失效并重建；订阅 `SessionSwitch`
与 `PowerModeChanged` 在解锁/恢复时重建；把 `OnHookEvent` 的空 catch（`:194-202`）
改为写日志；设置页暴露「输入监听状态」并提供「重新加载监听」按钮。

**③ 剪贴板隐私通道未披露且不可关闭**

划词默认经由系统剪贴板完成：`SelectionAppPolicy.cs:20-25` 只对 chrome/msedge 偏好
UI Automation，其余应用一律落到 `ClipboardSelectionReader`（`:56` 注入 `Ctrl+C` 读剪贴板）。
但 README 的隐私边界只声明「只把选中文字发给用户配置的服务、不保存历史、不加遥测」，
**没有披露选中文字会短暂出现在系统剪贴板上**——从而进入 Windows 剪贴板历史、在开启云
同步时随 Microsoft 账户跨设备同步、被任何剪贴板监控程序读到。也没有「不使用剪贴板注入」
的开关，用户只能把应用加进禁用名单（等于放弃该应用的划词）。恢复失败时原文还会留在
剪贴板上（`ClipboardSelectionReader.cs:74-86` 只在序列号未被改写时才恢复，否则直接失败
且不清理）。

建议：文档如实写明该路径及后果；检测 `HKCU\Software\Microsoft\Clipboard` 的
`EnableClipboardHistory`/`CloudClipboardAutomaticUpload` 并在设置页提示；提供
「仅 UI Automation / 仅 OCR」的全局或按应用选项。

**④ 真实翻译服务兼容层从未端到端验证（产品主干）**

这是最值得优先还的一笔债。已知风险点：

- `TranslationServiceOptions.cs:6` 默认模型 `deepseek-v4-flash`，`:14-15` 默认
  `ThinkingMode = Disabled`（不是 `ProviderDefault`），而
  `ChatCompletionRequestFactory.cs:42-50` 只要不是 `ProviderDefault` 就必然带 `thinking`
  字段 → **每个首启用户的第一条请求都带该字段**。
- 段落路径硬编码 `stream = true`（`OpenAiCompatibleTranslationService.cs:150-157`），
  只有单词路径有 400 降级（`:121-127`）；段落路径遇 400/404 直接失败，文案是
  「翻译服务拒绝了请求，请检查设置」（`:262-264`）。
- `SseContentReader.cs:84-88` 只有收到 `data: [DONE]` 才置 completed；流正常结束但无该行时
  `TranslateParagraphAsync:162-172` 抛 `StreamInterrupted` 并**丢弃全部已累积译文**。
- `App.xaml.cs:23-26` 的 30 秒整体超时对「读流式响应体」是否生效从未验证；若生效，
  长段落/思考模式会在 30 秒处截断且同样全丢。

`docs/development-status.md:55` 自认「真实 DeepSeek 在线响应、余额/限流账户状态仍未人工
验证」——即默认配置能否跑通、401/429/计费文案是否真的是用户看到的那句话，全部只有单测里
的假 HTTP 服务作证。

建议：用真实 Key 做一次最小验收并归档（默认配置翻译段落 + 单词，确认服务接受
`thinking`/`response_format`/`reasoning_effort` 的组合，否则把默认值改回 `ProviderDefault`；
逐个人为触发 401/429/5xx/余额不足并确认文案）；段落路径补 400/404 去参数重试；
SSE 在「内容非空但未见 `[DONE]`」时按成功或明确标记不完整处理，而不是丢弃；
把 30 秒拆成连接超时与流内空闲超时。

**⑤ 验证结论缺乏事实来源**

`.gitignore:10` 忽略 `artifacts/`，`git ls-files artifacts/` 为空——历次验证的
`edge-validation*.jsonl`、`foxit-selection.jsonl` 与一次性探针脚本全部不在版本控制内，
无法在回归时比对。唯一留存的是 `development-status.md` 的散文叙述，未验证项散落在各阶段
末尾，没有汇总表、没有关闭条件。

建议：在 `docs/` 下建「验证状态表」，每项固定四列（结论 / 验证方式 / 证据文件 / 最后验证
版本），未验证项必须写关闭条件；把仍有价值的关键证据与脚本提升为受版本控制的测试资产，
并让脚本把版本号写入证据文件；把本类「推理未验证」结论显式标记并给出收口动作。

### 7.2 功能候选（按价值 ÷ 成本排序）

| 功能 | 成本 | 价值 |
|---|---|---|
| **发音朗读** | 0.5–1 天 | 单词释义已解析 `phonetic`（`WordDefinition`）但用户听不到读音。接 `System.Speech.Synthesis`（系统自带、免网、免 Key）在卡片和生词本加喇叭按钮。对「英语学习」这个真实场景单价最低 |
| **生词本导出/导入** | 0.5–1 天 | 现在生词只能进不能出、锁死在 `%LocalAppData%`。支持 CSV/TSV 对接 Anki、欧路等。数据模型与仓储现成，把生词本从「记事本」变成可流转的学习资产 |
| **语言对配置 / 反向翻译** | 3–5 天 | 当前硬编码英文→简体中文：`TranslationPrompts` 固定、`TranslationModeDetector` 靠英文特征判单词、OCR 只有 `eng.traineddata`。这既是功能限制也是**定位限制**。建议拆两步：先做源/目标语言配置贯通请求与提示词，再单独评估多语言 OCR 与中文分词下的单词模式 |
| **自动更新** | 3–5 天 | 无签名安装包 + 手动重新下载是当前分发的真实摩擦。轻量方案：启动时查静态 JSON 里的最新版本号，有新版提示并打开下载页 |
| **真模糊亚克力** | 2–3 天 | `docs/ui-redesign-candidates/02-glassmorphism.md` §4 规划了「真模糊三档降级」，**档一（DWM 亚克力）至今未落地**，现在只到档二/档三（半透明/不透明纯色）。属把自家设计补完 |
| **翻译卡片键盘可达与无障碍** | 1–2 天 | 全项目零 `AutomationProperties`，而卡片是 `WS_EX_NOACTIVATE` 永不获得焦点的窗口，键盘与屏幕阅读器用户无法操作复制/取消/重试。按钮的 `RecognizesAccessKey` 因 `Content` 里没有 `_` 助记符而形同虚设 |
| ~~**公式转 LaTeX**~~ | ~~2–3 天~~ | **已随 1.3.6 实现**：卡片上的「转 LaTeX」按钮 + 「发送截图给视觉模型」开关（**1.4.0 起默认开启**；1.4.0 同时改为图像优先、OCR 文字降级为旁证）。见 `ocr.md` |
| **视觉请求的高清发送** | 0.5–1 天 | **1.4.0 部分落地**：≤ 20 万像素的框选会自动 2× 高质量插值（`OcrImageSizePolicy`），对本机 OCR 与视觉请求同时生效。**收益仍未度量**（无真实视觉端点），而且它是自动而非可选——本节原本主张做成可选开关、对着真实端点对照度量，这一步仍然没做 |
| **按任务选不同模型** | 1–2 天 | 1.3.6 的视觉请求只能走当前活动配置，想同时用文字模型翻译、视觉模型转 LaTeX 得手动切换。需要在 `ApplicationSettings` 加「任务 → profileId」映射，并贯通 `SettingsSnapshot` 与 `BuildTranslationOptions` |

---

## 八、建议推进顺序

| 阶段 | 内容 | 状态 |
|---|---|---|
| 先做 | 提交 1.3.2 的 DPI 修复 | **已完成**（随 1.3.3 一起；审查另外发现并修掉了回退分支的换算比例写反） |
| 1.3.3（补丁） | 第二节整体（三个存储的失败处理）+ 3.1 + 3.2 + 3.3 + 版本号单一真源 | **已完成**。Release 0 警告 0 错误，178/178 测试通过，安装包 `LightTranslate-Setup-1.3.3-x64.exe` 已生成 |
| 1.4.0（可观测性） | 7.1 ① 日志/崩溃/版本/导出诊断 + 7.1 ⑤ 验证状态表 | 待做。1.3.3 已让静默失败留下界面提示，但**发布版仍然不写任何日志**，用户报障时依旧拿不到现场 |
| 1.5.0（工程） | 第五节 CI + 覆盖率 + 分析器 + 6.1 抽出可测逻辑 | 待做 |
| 1.6.0（加固与功能） | 7.1 ② 钩子自愈 + ③ 剪贴板隐私 + ④ 真实服务验收 + 7.2 发音 + 生词导出 | 待做 |
| 后续 | 3.4 卡片流式重排 + 7.2 语言对配置 / 自动更新 / 亚克力 / 无障碍 | 按用户反馈决定优先级 |

> 1.3.3 的交付只经过单元测试与静态核对，**没有运行应用做界面目检**。新增的两个恢复提示
> 条、备份文件的实际生成、以及拒绝写入时的观感都还没有真人看过——这是下一轮首先要补的，
> 也正是 7.1 ⑤「验证结论缺乏事实来源」要解决的问题。

---

## 九、已知局限与未验证债务

以下事项**没有**被本文解决，且短期内无法靠代码审查消除，写在这里以免被当成已验证能力：

- **真实 DeepSeek 在线响应从未人工验证**（`development-status.md:55`）。本文第七条 ④ 的
  全部风险点都建立在此之上。
- **`Windows.Media.Ocr` 分支不可达。** 该分支只在发布包具备 MSIX 包身份时启用，当前 EXE
  安装器无包身份，因此这条路径是生产代码里的死代码，从未实机验证
  （`development-status.md:69-70`）。后续不要把未验证代码当成已验证能力。
- **多显示器/不同缩放的视觉验收未完成**，而 1.3.2 正在改的恰恰是这块
  （`selection-capture.md:120-121` 亦自述窗口定位仅有单元测试覆盖）。
- **Edge 双击单词的单词模式未确认**（`development-status.md:27`）。
- **安装包无代码签名**，公开分发前应完成。
- **视觉模型输出质量完全未验证**（1.3.6 遗留，1.4.0 未消除）：能否正确产出 `$...$`/`$$...$$`、
  能否处理矩阵与分段函数、是否仍会外包一层 ```` ```latex ````、非视觉模型返回的是 400 还是
  200+散文——全部只有本机假 HTTP 服务作证（自动化测试不得访问真实服务）。1.4.0 改动了这条
  链路的**输入**（图像优先、丢掉残缺 OCR 文字、2× 放大、默认开启），所以验证优先级比 1.3.6
  更高：输入变了，之前的任何经验都不再适用。
- **1.3.6 的视觉预算（2 MB）建立在一条未验证的假设上**：`HttpClient.Timeout = 30s` 是否
  覆盖请求体上传。若实际不覆盖，预算可以放宽。见上文 3.4。
- 本文中标记为「推理未验证」的结论（如 C2 的 dispatcher 优先级推理、C5 的 .NET 源码推断）
  本机无法复现验证，若在生产上被推翻，目前没有任何现成手段能发现——这正是 7.1 ⑤ 要解决的问题。
