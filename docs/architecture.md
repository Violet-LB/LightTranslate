# 架构基线

依赖方向保持为：

```text
LightTranslate.App -> LightTranslate.Infrastructure -> LightTranslate.Core
                   \-------------------------------> LightTranslate.Core
```

- `LightTranslate.Core`：不依赖 Windows UI 或网络的领域模型、文本规则和几何计算。
- `LightTranslate.Infrastructure`：全局选区、剪贴板、翻译接口、OCR、配置、凭据和日志。
- `LightTranslate.App`：WPF 窗口、托盘、输入事件和应用生命周期。
- `tests`：核心逻辑与基础设施的独立 xUnit 测试。

第一版发布架构为 x64。Windows 项目最低目标版本为 Windows 10 1809
（`10.0.17763.0`）；只在运行时探测并调用更高版本可用的能力。

## 阶段 3 运行结构

- `App` 负责单实例、设置快照、共享 `HttpClient`、托盘和显式退出。
- `SelectionTranslationController` 管理全局选区、软件禁用策略、请求取消和浮窗生命周期；
  开始新选区、按 `Esc`、切到禁用应用或暂停时会使旧请求失效。
- `SelectionAppPolicy` 规范化进程名并维护用户禁用名单；`SelectionCaptureService` 对
  Chrome/Edge 使用 UI Automation，对其他未禁用普通软件使用安全剪贴板回退。Foxit
  的多阶段剪贴板写入会先等待稳定；失败的拖选由鼠标几何限定的小区域本地 OCR 兜底，
  全程不调用 Foxit 不稳定的可访问性提供程序。
- `InstalledApplicationCatalogService` 合并开始菜单快捷方式、App Paths 和卸载登记，
  去除安装器、更新器及系统宿主，只把可映射到真实进程名的程序交给设置页下拉菜单。
- `OpenAiCompatibleTranslationService` 负责请求体、Authorization、SSE、单词 JSON 重试和
  用户可理解的错误分类，不持有或记录翻译历史。
- `UserSettingsRepository` 把模型配置元数据和普通设置写入
  `%LocalAppData%\LightTranslate\settings.json`；`DpapiApiKeyStore` 把按配置 ID
  映射的多套 API Key 作为一个版本化密文写入 `credentials.dat`。加载旧版单 Key 文件时
  会自动迁移到默认模型配置。
- `VocabularyBookService` 对词条执行规范化、去重、更新和删除，并通过
  `VocabularyBookRepository` 原子写入本机 `vocabulary.json`。
- `StartupRegistrationService` 在当前用户的 Windows Run 项中保存带 `--background` 的
  启动命令，并兼容发布 EXE 与开发环境 `dotnet.exe + LightTranslate.dll` 两种启动方式。
- `TranslationCardWindow` 只呈现当前请求，支持流式段落、结构化单词释义、复制、取消、重试、
  边缘避让、翻译完成后的四边与四角缩放，以及默认折叠的生词本抽屉。抽屉展开时译文区
  与生词区使用带最小高度约束的星型分栏，可拖动中间分隔条调整比例；折叠按基准高度恢复。
  翻译完成后的卡片还能**钉住**：钉住的卡片不再被点击别处、切换前台应用或暂停划词收起，
  后续翻译改为另开一张新卡，从而支持多张结果并排对照。卡片实例由
  `SelectionTranslationController` 按需创建并管理（一张活动卡 + 至多 5 张钉住卡），
  因为 `TranslationCardWindow` 关闭后无法再 `Show()`，所有异步回写都以 `IsClosed` 兜底。

## 阶段 4 OCR 结构

- `GlobalHotkeyService` 通过隐藏消息窗口注册不重复触发的全局快捷键；冲突时恢复上一组绑定。
- `ScreenRegionSelector` 为每台显示器创建独立顶层遮罩，统一使用物理屏幕坐标合并跨屏选区。
- `ScreenCaptureService` 把选区编码为内存 PNG，交给拥有并清零字节的 `OcrImage`。
- `FallbackOcrService` 先探测 `Windows.Media.Ocr`，不可用或调用失败时改用共享且串行访问的
  Tesseract 5 英文引擎。
- `OcrCaptureController` 负责选择、捕获、识别和取消，并把清洗后的文本交回既有
  `SelectionTranslationController`，复用长度限制、翻译请求、卡片和错误处理。

## 公式转 LaTeX 结构

未引入任何新依赖（无公式渲染库、无新 NuGet 包），依赖方向不变。

- `Core/Text/CodeFence`：把模型输出最外层的 ```` ``` ```` 围栏剥掉。原先私有在
  `WordResponseParser` 里，本次提取出来供单词与 LaTeX 两条路径共用。
- `Core/Translation/LatexConversionRequest`：文字 + 可选 PNG 的请求契约。
- `Core/Translation/LatexSourcePolicy`：纯函数，决定按钮是否可用、发文字还是发截图、
  以及是否因超过 2 MB 预算而降级（`MaximumVisionImageBytes`）。
- `Core/Translation/LatexTextTrustPolicy`：纯函数，判断 OCR 文字是否像正常英文散文
  （存在长度 ≥ 3 的连续拉丁字母串）。有截图时截图才是原文；文字不像散文时整段丢掉，
  改用固定提示语，避免模型照抄 `Gi = fo(xi)` 这类识别错误。
- `Core/Translation/LatexResponsePolicy`：响应归一（去围栏、`\r\n` 归一）与可用性判定。
- `Infrastructure/Translation/ChatCompletionRequestFactory.CreateLatexJson`：构造多模态
  请求体；base64 在第一个 `await` 之前同步编码完成。
- `Infrastructure/Translation/OpenAiCompatibleTranslationService.ConvertToLatexAsync`：
  非流式、无 `response_format`，复用既有的 `SendBodyAsync` / `EnsureSuccessAsync` /
  `ParseCompletion` 与错误分类。
- `TranslationCardWindow` 新增 LaTeX 抽屉：等宽只读 `TextBox`（可选中、Ctrl+C）+
  “复制 LaTeX”按钮。抽屉独占第 5 行——**不能插在译文行与生词本行之间**，否则
  `ResizeBehavior="PreviousAndNext"` 的分隔条会改成调整“译文 ↔ LaTeX”的比例。
- 截图的生命周期：`OcrCaptureController` 在 `using var image` 作用域内复制（`OcrImage.Dispose`
  会清零 `PngBytes` 指向的同一块数组），经 `SelectionTranslationController` 转交给**卡片**；
  卡片是最终所有者，只在 `Closed` 时清零。关闭是卡片移出集合的唯一入口，因此覆盖全部关闭路径。
  控制器另用独立的 `_latexVersion` / `_latexCancellation`，绝不复用翻译请求的取消源。
