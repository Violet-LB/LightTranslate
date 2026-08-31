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

## 阶段 4 OCR 结构

- `GlobalHotkeyService` 通过隐藏消息窗口注册不重复触发的全局快捷键；冲突时恢复上一组绑定。
- `ScreenRegionSelector` 为每台显示器创建独立顶层遮罩，统一使用物理屏幕坐标合并跨屏选区。
- `ScreenCaptureService` 把选区编码为内存 PNG，交给拥有并清零字节的 `OcrImage`。
- `FallbackOcrService` 先探测 `Windows.Media.Ocr`，不可用或调用失败时改用共享且串行访问的
  Tesseract 5 英文引擎。
- `OcrCaptureController` 负责选择、捕获、识别和取消，并把清洗后的文本交回既有
  `SelectionTranslationController`，复用长度限制、翻译请求、卡片和错误处理。
