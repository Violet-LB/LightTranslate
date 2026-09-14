# 开发状态

## 阶段 1：环境检查与工程骨架

- 工作区初始状态：空白 Git 仓库。
- 初始环境：只有 .NET 7/9 运行时，没有 .NET SDK。
- 已安装项目本地 .NET 8 SDK 8.0.423；`.dotnet/` 不纳入版本控制。
- 未在常见路径发现 Windows SDK 的 `makeappx.exe` 或 `signtool.exe`。
- 已创建 WPF 应用、Core、Infrastructure 和两套 xUnit 测试项目。
- 实际执行 `scripts/build.ps1`，完成 Restore、Release 构建和测试。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 21 项、Infrastructure 8 项，共 29/29 通过。

## 阶段 2：高风险选区技术验证

- 已实现低级鼠标钩子、前台窗口事件、Chrome/Edge 进程白名单和 200 ms 稳定等待。
- 已实现 UI Automation `TextPattern` 首选路径和安全剪贴板回退。
- 已实现 28 DIP 翻译图标、假翻译卡片、`Esc`/外部点击/前台切换关闭。
- 已在真实 Chrome、Edge 网页及两者的内置 PDF 阅读器中读取有效选区并取得边界。
- 已在 Chrome 网页、Edge 网页和 Edge PDF 完成图标点击及假翻译服务交接。
- 三次纯文本剪贴板哨兵测试均保持不变。
- 自动化测试新增进程白名单、序列号竞争、常见剪贴板格式克隆和不安全格式拒绝。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 35 项、Infrastructure 10 项，共 45/45 通过。
- Edge 网页和 Edge PDF 已按验证文档完成人工复测；诊断均显示 UI Automation 成功、取得
  边界并进入假翻译服务。
- Edge 双击单词的诊断长度为 23 个字符，无法独立证明单词模式，保留为未确认；Chrome
  双击单词已经通过。
- Chrome 中 UI Automation 成功，真实剪贴板回退路径未被强制触发。

## 阶段 3：应用生命周期、真实翻译与产品界面

- 已移除运行时假翻译服务；选区点击后接入真实 OpenAI Chat Completions 兼容客户端。
- 已实现托盘常驻、划词启用/暂停、设置、OCR 入口提示和显式退出。
- 已实现单实例互斥与已有实例唤醒；实际启动第二个进程后只出现一个设置窗口。
- 已实现首次引导和产品化设置页：密码框 API Key、Base URL、模型、DeepSeek non-thinking、
  连接测试、OCR 状态、系统主题、当前用户开机启动和隐私说明。
- API Key 使用 Windows DPAPI CurrentUser 加密到独立文件；设置 JSON 不包含 Key。
- 默认 Base URL 为 `https://api.deepseek.com`，默认模型为 `deepseek-v4-flash`。
- 已实现 HTTPS 限制（只对 loopback 测试地址允许 HTTP）、复用 `HttpClient`、30 秒超时、
  Authorization 请求头和独立 system/user 消息。
- 已实现 SSE 流式段落翻译、10 秒“仍在翻译”、取消、空响应/坏 JSON/中断处理。
- 已实现单词结构化 JSON、JSON 模式优先、无效响应最多重试一次和通用服务回退。
- 已实现 401/403、计费、429、5xx、DNS/网络、TLS、超时、空响应和流中断的简体中文错误。
- 已实现产品翻译卡片：段落/词典布局、可选择正文、复制、取消、重试、关闭和位置刷新；
  翻译完成后可拖动四边或四角调整大小，正文随尺寸变化并在空间不足时滚动。
- 已实现本地生词本：单词自动提取中文释义、词性和读音，短语自动使用译文；重复词条更新
  而不新增副本。卡片内提供默认折叠抽屉，托盘可打开支持搜索、编辑和删除的完整窗口。
- 生词数据原子保存到 `%LocalAppData%\LightTranslate\vocabulary.json`，不会上传。
- 自动化测试包含本机 TCP 假 HTTP 服务的 SSE、普通 JSON 和请求取消，不访问真实 API。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 35 项、Infrastructure 45 项，共 80/80 通过。
- 已实际目检首次引导和常规设置界面；空 Key 显示“尚未配置 API Key”；点击稍后设置后
  进入无主窗口托盘状态；再次启动能唤醒唯一设置窗口。
- 未使用用户 API Key，因此真实 DeepSeek 在线响应、余额/限流账户状态仍未人工验证。
- 当前机器没有全局 .NET 8 Desktop Runtime；`scripts/run-app.ps1` 使用项目本地运行时可
  正常启动。直接双击框架依赖 EXE 和最终安装体验留待打包阶段解决。

## 阶段 4：OCR 框选

- 已实现可配置单键全局快捷键，默认 `F8`；设置页同时提供“立即框选”，托盘菜单也
  可启动 OCR。
- 已实现每显示器独立半透明选择层、物理像素坐标、负坐标和 DPI 感知的跨显示器框选；
  `Esc` 或右键可取消。
- 已实现 GDI 屏幕区域捕获，PNG 只存在于内存，识别结束或取消后立即清零并释放；超过
  4,000 万像素的区域会被拒绝。
- 已实现 `IOcrService` 抽象、Windows OCR 能力探测和 Tesseract 自动回退。开发环境没有
  包身份时实际使用 `Tesseract 5 · English`。
- 已实现 `Windows.Media.Ocr` 英语识别路径；它只在发布包具备包身份且系统英语 OCR
  可用时启用，当前未打包开发构建无法实机验证该分支。
- 已随应用提供 `tessdata_fast` 的 `eng.traineddata`，首次使用不联网下载。
- 已实现 OCR 文字清洗、有效英文检查、无英文提示、8,000 字符限制以及直接打开翻译卡片。
- 已实现快捷键冲突提示；新注册失败时恢复上一组可用快捷键。
- 已补充仓库内自生成英文测试图片、Tesseract 真实识别测试、OCR 回退模拟测试、文本清洗
  和快捷键解析测试。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 51 项、Infrastructure 51 项，共 102/102 通过。
- 已实际目检设置页显示绿色 `Tesseract 5 · English` 状态，并成功通过全局快捷键显示
  全屏框选层。
- 本轮自动界面拖框受到用户输入检测中断，尚未记录一次从真实屏幕拖框到翻译卡片的完整
  人工验收；Tesseract 图片识别和后续交接逻辑已由自动化测试覆盖。

## 界面与托盘视觉优化

- 已建立统一的颜色、按钮、圆角输入框、状态色和焦点/悬停/按下样式。
- 设置页改为品牌页头、分区卡片和固定保存栏；翻译服务、划词/OCR、应用选项与隐私边界
  的信息层级更清晰。
- 翻译卡片加入品牌图标、顶部状态色、优化后的可选正文和统一操作按钮；28 DIP 划词按钮
  使用同一品牌图标。
- 已生成启用态与暂停态多尺寸 ICO/PNG。EXE、窗口标题栏和托盘使用真实轻译图标，不再
  使用系统 `.NET` 或信息图标。
- 托盘菜单显示划词状态和当前 OCR 快捷键，菜单文案统一为“划词翻译”“OCR 框选”
  “打开设置”“退出轻译”。
- 已在真实 Windows 窗口中逐段目检页头、翻译服务、OCR 状态、应用选项和隐私区。
- Release 构建结果：5 个项目成功，0 警告，0 错误；测试仍为 102/102 通过。

## 全局划词、软件禁用名单与开机启动

- 已把阶段 2 的 Chrome/Edge 进程白名单升级为用户可配置的软件禁用名单；名单以外的普通
  桌面软件均进入划词捕获流程。
- 禁用项支持进程名、EXE 名或完整路径，保存时会去除路径和 `.exe` 后缀、忽略大小写并
  去重；设置页可逐行编辑，也可一键恢复推荐名单。
- 设置页新增本机已安装程序下拉菜单：综合开始菜单、App Paths 和卸载登记，显示程序名称
  与进程名；选中后自动加入，重复项不会再次添加，仍可在文本名单中手动删除。
- 推荐默认禁用 Windows Terminal、cmd、PowerShell 和 pwsh。为避免中断命令，终端类进程
  不会自动发送 `Ctrl+C`。
- 切换到禁用软件时会立即取消当前请求并隐藏划词按钮或翻译卡片。
- 已完善“开机自动启动”选项：当前用户登录 Windows 后以 `--background` 静默进入托盘；
  启动命令同时兼容发布 EXE 和项目本地 `dotnet.exe + LightTranslate.dll`。
- 已新增进程名规范化、禁用判定、终端回退保护、设置持久化和启动命令测试。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 58 项、Infrastructure 65 项，共 123/123 通过。

## EXE 安装包与发布验证

- 已增加自包含 `win-x64` 发布配置；目标电脑不需要预装 .NET 8。
- 已增加 Inno Setup 7 每用户 EXE 安装器，无需管理员权限，默认安装到
  `%LocalAppData%\Programs\LightTranslate`。
- 安装器包含 Tesseract 英文模型、模型许可证和第三方组件声明，不在首次 OCR 时下载。
- 已增加 `scripts/build-release.ps1`，依次执行清理、Restore、Release 构建、全部测试、
  自包含发布、安装器编译和 SHA-256 生成。
- 已增加 `scripts/bootstrap-inno-setup.ps1`，只接受 Authenticode 有效且签名者包含
  `Pyrsys B.V.` 的官方 Inno Setup 安装器。
- 已增加 `scripts/test-installer.ps1`，并在本机真实完成静默安装、启动已安装 EXE、
  验证 Tesseract 模型、静默卸载、安装目录清理和开机启动项清理。
- 最终 Release 构建为 0 警告、0 错误；Core 58 项、Infrastructure 65 项，共 123/123
  通过。
- 当前 EXE 安装器未使用生产代码签名证书；分享时提供 SHA-256，公开分发前应完成可信
  代码签名。

## 1.0.1 交互与稳定性修复

- Windows 应用程序日志确认旧版运行期间 Obsidian 和 Foxit PDF Editor 出现过
  `Application Hang`；代码审查发现旧版会在所有普通单击后尝试读取选区，并把低级输入
  钩子安装在 WPF 界面线程上。
- 鼠标和 `Esc` 钩子已迁移到独立消息线程，原生回调只投递轻量事件后立即返回；新增测试
  验证两个钩子线程均与调用线程分离。
- 捕获入口改为只接受拖选或符合系统双击时间/距离的双击选词；普通单击不会运行
  UI Automation 或剪贴板回退。
- 捕获前后均校验释放时的前台窗口，避免双击启动程序后错误扫描新打开的软件。
- 前台 Document 查找由无界 `FindAll` 收紧为第一个匹配项，并增加 1.2 秒 UI Automation
  上限，降低可访问性树异常时的资源占用。
- 翻译标识锚点改为鼠标释放点；翻译卡片页头支持拖动，用户拖动后流式更新不再重置位置。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 64 项、Infrastructure 67 项，共 131/131 通过。
- 新构建已在本机后台运行 20 秒：钩子监听成功、进程持续响应、空闲 CPU 增量为 0，
  工作集保持 212.27 MiB，测试后已停止该进程。
- 发布载荷由单文件模式调整为多文件自包含模式；用户收到的安装器仍是单个 EXE。最终
  载荷实测工作集约 196 MiB，相比单文件模式约 355 MiB 减少约 159 MiB，目标电脑仍
  不需要安装 .NET。

## 1.0.2 跨程序划词、OCR 与未响应修复

- Windows 应用程序日志确认 1.0.1 运行期间 Foxit PDF Editor 仍出现过
  `Application Hang`。为隔离第三方可访问性提供程序，UI Automation 现在仅用于已完成
  真实验证的 Chrome 和 Edge；Foxit、Obsidian、Office、记事本等其他未禁用普通软件直接
  使用安全剪贴板路径。
- 修正 64 位 Windows `INPUT` 联合体布局：旧实现缺少 `MOUSEINPUT`，结构体只有 32 字节，
  `SendInput` 以错误 87 拒绝模拟复制；现为原生要求的 40 字节，并有布局测试保护。
- OCR 框选期间会显式保持捕获状态，不再因遮罩关闭后前台恢复到禁用程序而取消；鼠标目标
  归属在低级钩子回调时记录，避免延迟处理把框选拖动误判成外部划词。
- Windows 11 记事本真实双击与拖选回归已通过：两次均识别到允许应用、使用
  `ClipboardFallback` 捕获英文并出现翻译标识。纯白 WPF 测试面的 OCR 真实框选回归也已
  通过。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 70 项、Infrastructure 68 项，共 138/138 通过。

## 1.0.3 视觉系统升级

- 翻译卡片移除旧版顶部彩线，重构为柔和渐变标题区、语义化状态胶囊、独立正文面板与
  轻量操作区；关闭和复制改用矢量图形，正文使用更适合中文阅读的字重、字号与留白。
- 加载、流式生成、完成、错误和复制结果使用统一但可区分的状态颜色；单词释义为词性和
  释义提供独立信息层级。
- 应用图标从单个粗体“译”字升级为叠放的双语对话卡与 `A / 文` 标识，使用靛紫渐变、
  青色高光和更克制的阴影；暂停态改为低饱和版本加独立暂停徽章。
- 已重新生成 16、20、24、32、40、48、64、128 和 256 像素 ICO 帧，并逐级检查激活态、
  暂停态的小尺寸可读性。
- 已对真实 Release WPF 翻译卡片执行窗口内容截图检查，确认圆角、阴影、标题、状态、
  正文与操作区没有裁切或重叠；视觉预览入口在检查后已从正式代码移除。

## 1.0.4 Foxit 与卡片拖动修复

- 修正全局鼠标钩子的交互归属：鼠标从轻译窗口内按下后，即使拖动到窗口外松开，整段
  交互仍视为轻译内部操作。真实完成翻译后拖动卡片，卡片保持可见且没有产生新的划词事件。
- 实测确认 Foxit PDF Editor 2025.1 的 UI Automation 查询会导致 Foxit 出现
  `Application Hang`，因此 Foxit 明确保持在 UI Automation 禁止范围内。
- Foxit 的复制会连续写入多个剪贴板阶段；安全回退现在仅针对 Foxit 等待短暂稳定后读取
  最终文本，并在序列号未再次变化时恢复原快照。真实 Foxit 拖选和双击选词均通过，
  捕获方式为 `ClipboardFallback`。
- Foxit 拖选在安全复制仍失败时，会按鼠标按下与松开点生成窄幅屏幕区域，仅在本机内存中
  截图并使用 Tesseract OCR；不扫描窗口树，也不调用 Foxit 内部接口。
- Release 构建为 0 警告、0 错误；新增鼠标交互归属、Foxit 策略和 OCR 区域几何测试后，
  Core 76 项、Infrastructure 70 项，共 146/146 通过。
- Release 构建结果：5 个项目成功，0 警告，0 错误。
- 测试结果：Core 70 项、Infrastructure 68 项，共 138/138 通过。

## 1.2.0 多模型配置

- 设置页支持保存多套翻译服务配置；每套配置分别保存显示名称、API Key、Base URL、
  模型名、思考模式和思考等级。
- 思考模式支持服务默认、关闭和开启；思考等级支持服务默认以及 `none`、`minimal`、
  `low`、`medium`、`high`、`xhigh`、`max`。两者独立发送，不支持时可以不发送。
- 可通过下拉框切换当前配置，也可新建和删除；至少保留一套配置，重复名称和无效接口
  地址会在保存时明确提示。
- 当前选中的配置会立即提供给划词翻译和 OCR 翻译，不需要重启应用。
- 配置元数据保存在普通设置 JSON；所有 API Key 按配置 ID 汇总后由 Windows DPAPI
  CurrentUser 加密，普通设置文件仍不包含密钥。
- 旧版单模型设置和原加密 API Key 会自动迁移为第一套默认配置，无需重新填写。
- 已通过真实 WPF 界面冒烟测试，覆盖两套配置加载、切换字段、新建配置和按钮状态。
- Release 构建为 0 警告、0 错误；Core 79 项、Infrastructure 76 项，共 155/155 通过。

## 1.2.1 翻译卡片分栏修复

- 生词本展开后，译文区与生词区改为带最小高度约束的上下分栏，中间提供鼠标可拖动的
  水平分隔条。
- 移除依赖旧“增加高度差”的折叠计算，改为记录折叠前基准高度；外框缩放时同步更新
  基准，拖动分隔条只改变两区比例。
- 折叠生词本会恢复基准高度并让译文区重新占满可用空间，不再出现译文区被挤压消失。
- 已通过真实 WPF 行为冒烟测试：展开、改变分栏比例、折叠后窗口高度恢复误差不超过
  2 像素，译文区保持可见且生词本回到折叠标题高度。

## 1.2.2 界面设计升级

- 按选定的 Fluent Compact 方向统一翻译卡片、设置页和完整生词本：主色调整为更克制的
  灰紫色，正文、弱化文字、表面、边框、成功和错误状态使用共享设计令牌。
- 翻译卡片改为带柔和边框和阴影的中等字重阅读区、全宽可拖动分隔带、连续生词抽屉和
  稳定底部操作区；主按钮使用实色紫，不再依赖高饱和渐变。
- 生词抽屉的折叠态压缩为约 38 像素的单行标题；短句译文区保留完整阅读高度且不会出现
  不必要的滚动条，点击标题仍可展开完整预览并恢复拖动分隔。
- 设置页移除大面积渐变和重复阴影，输入框、下拉框、按钮、复选框、焦点态和分区表面
  使用统一尺寸、圆角与交互反馈。
- 完整生词本的列表改为连续行结构，选中、悬停、搜索、编辑和危险操作使用一致的语义色。
- 已对 430 × 620 翻译卡片、780 × 830 设置页和 920 × 660 生词本执行真实 WPF 渲染；
  设计对照发现的底部提示重叠已修复，`design-qa.md` 最终结果为 `passed`。
- 发布流程现会在成功生成安装包后自动执行迭代清理：删除发布中间目录、项目
  `bin/obj`、CLI/下载缓存和测试临时文件，同时保留源码、离线 SDK、NuGet 依赖、
  Inno Setup 与最新安装包，避免每次迭代持续占用磁盘。

## 1.2.3 OCR 单键快捷键

- OCR 全局快捷键由修饰键组合改为单个功能键触发，默认 `F8`。
- 设置页改为 `F1`–`F11` 下拉选择，避免自由输入无效组合，也避免普通字母和数字在日常
  输入时误触 OCR。
- 旧版保存的 `Ctrl+Shift+O` 等组合会在加载设置时自动迁移为 `F8`；有效的单功能键会
  规范化后继续保留。
- OCR 覆盖层回归脚本同步改为真实发送单个 `F8` 按键。

## 1.3.0 玻璃拟态皮肤与深色模式

- 接入 `Themes/Light.xaml` 与 `Themes/Dark.xaml` 双套令牌，新增 `ThemeManager` 在启动时
  按“跟随 Windows 主题”切换，主题变化时通过 `SystemEvents.UserPreferenceChanged`
  实时刷新。
- 设置页、翻译卡片、生词本、划词按钮与 OCR 覆盖层的硬编码颜色统一收敛到主题令牌，
  均使用 `DynamicResource` 支持运行时换肤；浅色/深色各一套语义色。
- 托盘右键菜单同样区分浅色/深色外观，包含分隔线、悬停与状态文字颜色。
- 翻译卡片状态色、OCR 覆盖层遮罩/选框色、划词按钮阴影色随主题保持一致。
- 版本号提升到 `1.3.0`；Release 构建 0 警告、0 错误，Core/Infrastructure 自动化测试
  全部通过。

## 1.3.1 划词翻译剪贴板回退修复

- 修复剪贴板包含不可读 `Bitmap` 格式（例如延迟渲染格式的源程序已退出）时，
  `ClipboardSnapshot.TryCapture` 的 `GetData` 抛出 `OutOfMemoryException` 导致
  划词翻译整体失败的问题。
- `ClipboardSnapshot` 对单个格式的 `OutOfMemoryException` 视为“无法安全克隆”；
  `ClipboardSelectionReader` 在剪贴板无法快照且不含文本时仍继续执行“模拟复制并读取”，
  完成后不再尝试恢复（因为无法恢复），保证用户在有不可读图片剪贴板时仍能划词翻译。
- 真实 WinForms 目标窗口回归验证通过：拖选后 `selection_captured`（ClipboardFallback，
  长度 47）。
- 版本号提升到 `1.3.1`，Release 构建与全量测试通过。

## 1.3.2 跨显示器划词图标 DPI 修复

- 修正 `SelectionIconWindow` 在非 100% 缩放显示器上出现时被裁切的问题：固定 DIP 尺寸
  改为填充布局，并在 `WM_DPICHANGED` 之后重新断言物理矩形。
- `WindowPlacementService.PlaceAndShow` 增加「设计尺寸」参数与 `ApplyPhysicalRect`，
  在窗口按下前把 `Left/Top` 换算到目标显示器比例，使 HWND 直接建在目标显示器上。
- 审查发现回退分支（窗口尚无 `PresentationSource` 时）把换算比例写反了：该值是第 85 行
  除法所需的「像素/DIP」，却写成了 `96 / dpi`（其倒数）。150% 显示器下会把 Left/Top
  放大 2.25 倍，使首次定位落到错误位置、随后才被 `SetWindowPos` 掩盖。已改为
  `dpi / 96`，与 `TransformToDevice.M11` 分支一致。

## 1.3.3 持久化安全、OCR 错误分类与版本号单一真源

本版本的起点是 `docs/roadmap.md` 第八节的 1.3.3 批次。

**P0：三个持久化文件共用「读取失败即视为空、随后写入即销毁」模式**

- 新增 `Storage/StorageFile.cs`：写临时文件 → `FileOptions.WriteThrough` 与
  `Flush(flushToDisk: true)` 刷盘 → 再改名；掉电不再可能留下被误判为损坏的截断文件。
- 新增 `StorageLoadStatus`，三个仓储区分四种状态：`Missing`（首次使用）／`Loaded`／
  `Recovered`（内容无法解析、原文件已改名备份）／`Unreadable`（当前读不出来，拒绝写入）。
  读取失败与解析失败分开处理：文件被其他程序占用时**不再**把很可能完好的文件改名搬走，
  而是本会话内拒绝一切写入，避免覆盖。
- `StorageWriteRefusedException` 让界面能说明「为什么没保存」，而不是复用通用 IO 文案。
- `settings.json` 与 `vocabulary.json` 的内存快照同时暴露加载状态，设置页与生词本窗口
  在顶部显示可见的红色提示条（说明原因与备份路径）。
- `credentials.dat`：`ReadAsync` 返回 `CredentialReadResult`，区分「没有凭据」与
  「解密失败」；`WriteAsync` **不再删除文件**，空载荷写成一份可解密的空文档。
- 设置窗口保存不再销毁「元数据已丢失的配置」的凭据：recovered 加载时仓储会把自己在
  加载阶段读到的 Key 并回待写字典（调用方同名覆盖）。这是本轮审查发现的残留路径，
  否则用户点一次保存就会把自定义配置的 API Key 整份抹掉且无备份。
- 仓储不再自行判断「孤儿凭据」。清理发生在设置窗口：它只把当前配置的 Key 交给仓储，
  删除配置本身就已排除对应 Key。少一处能静默删除密钥的地方。
- 凭据写入成功后刷新凭据状态，使「清空 API Key」不再被静默跳过、恢复横幅也不再重复。
- `vocabulary.json` 加载不再顺带做清理：`Id` 缺失改为补新 Id、`null` 字符串归一为空串，
  `null` 词条不再导致启动时 `NullReferenceException` 退出。
- 回归：以上均为「先备份、后覆盖」，在无法备份时拒绝写入；`Unreadable` 状态下设置页会
  明确提示原因与处置方式。

**OCR 与错误分类**

- 划词捕获在 OCR 回退 `await` 之后补上版本复查：此前用户取消后，过期的本地识别结果仍会
  改写当前选区并在旧位置重新弹出划词图标（仅 Foxit 走该路径）。
- `TesseractOcrEngine` 在耗时的 `GetText()` 之后补一次取消检查。
- `FallbackOcrService` 的 Windows 分支补 `catch (OcrException) { throw; }`：识别成功但
  无英文是图像结论而非引擎故障，此前会被当成故障白跑一遍 Tesseract，并在两个引擎都
  无所得时误报「OCR 引擎不可用」。
- 畸形 SSE 分片抛出的 `InvalidDataException` 映射为 `InvalidResponse`（它继承
  `SystemException` 而非 `IOException`，此前整条逃出错误映射）。
- 配置类错误（未配置 Key／配置无效／无权限）不再显示「重新尝试」，改为提供「打开设置」；
  此前这类卡片既无法通过重试解决，也没有任何通往设置页的入口。
- 生词本保存失败在窗口与卡片两条路径上都给出中文原因（含「拒绝写入」这一终态），
  不再显示带绝对路径的英文框架消息，也不再吞掉重名等校验原因。
- 保存设置改为先落盘再写注册表 Run 项：存储写入失败不再被误报成
  「无法修改开机启动设置」。

**版本号单一真源**

- `LightTranslate.App.csproj` 的 `<VersionPrefix>` 成为唯一真源；`build-release.ps1`
  从中读取并校验，把 `-p:Version` 传给 restore/build/test/publish 四个阶段
  （此前只传给 publish，直接跑默认参数会产出错误版本号的安装包）。
- `packaging/LightTranslate.iss` 去掉兜底版本号，缺少 `-DAppVersion` 时直接编译失败。
- `app.manifest` 的 `assemblyIdentity` 版本由发布脚本校验一致性。
- `test-installer.ps1` 改取最近生成的安装包并打印实际路径，不再硬编码版本号。
- 文档同步：`CLAUDE.md` 与 `docs/release.md` 的发布命令已更新。

**构建与产物**

- Release 构建 0 警告、0 错误。
- 测试结果：Core 81 项、Infrastructure 97 项，共 178/178 通过（1.3.1 时为 160 项）。
- 安装包：`artifacts/installer/LightTranslate-Setup-1.3.3-x64.exe`，
  SHA-256 `40d9ead82516d1279d4d862796550b4c3c0e8a36e6324eab5d100533ba43683a`；
  已验证 `ProductVersion`/`FileVersion` 均为 1.3.3。
- 1.3.2 的安装包未被删除，已移到 `artifacts/backup-installer/`。

**本轮未人工验证**

- 新增的两个恢复提示条只做了静态核对（XML 良构、令牌在两套主题中都存在、`x:Name` 与
  code-behind 对齐），**没有真实打开窗口目检**——本轮未运行应用。
- 恢复路径没有在真实运行中复现过：备份文件的实际生成、提示条的实际外观、以及
  `Unreadable` 状态下托盘开关被拒绝写入时的观感，均只有单元测试覆盖。
- 真实 DeepSeek 在线响应、多显示器/不同缩放的视觉验收仍然未做（与 1.3.2 相同）。

## 1.3.4 设置页滚轮误触与卡顿修复

- **用户反馈**：在实际体验 1.3.3 时发现「在设置里操作特别卡顿（有时，比如鼠标滚轮上下
  滚动时）」。
- **根因**：WPF 的 `ComboBox` 只要曾经获得过键盘焦点（例如用户点过一次并选了模型），
  即使下拉框处于关闭状态，也会把滚轮当成换项操作——官方 `OnMouseWheel` 的门槛只有
  `IsKeyboardFocusWithin`，没有 `IsMouseOver` 或空列表判断。而设置页里的「换项」并不
  无害：
  - `ProfileComboBox` → `CaptureCurrentProfile()` + `PopulateProfileFields()` 重建整个
    表单，并取消进行中的连接测试；
  - `InstalledApplicationsComboBox` → 把光标经过的程序**静默写进软件禁用名单**，
    并调用 `DisabledApplicationsBox.ScrollToEnd()`；
  - `ThinkingModeComboBox`／`ReasoningEffortComboBox`／`OcrHotkeyComboBox` → 静默改变
    将被保存的值（例如把 OCR 快捷键从 `F8` 改掉）。
  另外 `ComboBox` 会把滚轮事件标记为已处理，所以页面本身根本不滚动。这同时解释了
  「卡顿」（每次换项都要重建表单／滚动列表框）与「有时」（只有焦点落在下拉框上时才会
  触发，取决于用户此前点没点过、光标经不经过）。
- **修法**：在 `App.xaml` 的隐式 `ComboBox` 样式中挂 `PreviewMouseWheel`，下拉关闭时
  拦下滚轮并**转发给外层滚动区**（这样页面仍能正常滚动，而不是滚不动）；下拉展开时
  保持原有滚动列表的行为。一处修改覆盖全应用所有下拉框。
- **验证**：用隔离的 WPF 测试台复刻 WPF 的输入派发顺序（先 `PreviewMouseWheel` 隧道，
  未被处理才冒泡 `MouseWheel`），实测结果：
  - 无修复：三次滚轮把 `SelectedIndex` 从 1 变成 4，`VerticalOffset` 保持 0（页面不滚）；
  - 有修复：`SelectedIndex` 保持 1，`VerticalOffset` 从 0 变为 48（页面正常滚动）。
  该测试台是临时脚本，**未纳入仓库**；`App.xaml` 的 `EventSetter` 与处理函数签名由 XAML
  编译器在构建期校验（写错会直接构建失败），但 App 层仍无自动化测试项目。
- Release 构建 0 警告、0 错误；测试结果：Core 81 项、Infrastructure 97 项，共 178/178 通过。
- 安装包：`artifacts/installer/LightTranslate-Setup-1.3.4-x64.exe`，
  SHA-256 `405c303156cca604acfa55efc76e024bfca88f7de52bb2fc748e4710a6b32f48`。
- 已在本机静默安装并启动验证：安装版本 `1.3.4`，进程存活且响应，工作集 179 MiB；本地用户数据（`settings.json`／`credentials.dat`／`vocabulary.json`）时间戳未变。
- 1.3.3 的安装包已移到 `artifacts/backup-installer/`，其文档记录的 SHA-256 仍可核验。
- **未验证**：以上验证均为程序化派发事件，**没有用真实鼠标滚轮人工确认**；请在实际滚动
  设置页时确认卡顿是否消失、页面是否正常滚动。

## 1.3.5 翻译卡片钉住功能

**做了什么**

- 翻译完成后的卡片右上角新增钉子按钮：钉住后卡片不再被「点击别处、切到禁用应用、托盘
  暂停划词、开始 OCR 框选」收起，后续划词/OCR 翻译**另开一张新卡片**，从而支持多张结果
  并排对照。卡片自身的关闭按钮与 `Esc` 仍然生效；点击卡片外部不再关闭钉住的卡片。
- `Esc` 改为逐张收起：先收未钉住的当前卡片，之后每按一次收**最近钉住**的那张。
- 同时最多钉住 5 张，钉第 6 张时自动收起最早钉住的那张。
- 钉住状态与卡片位置都不落盘，仅本次会话有效（`settings.json` 未新增字段，设置页未改）。
- 钉住按钮只在完成态可见。进行中的卡片钉不住，避免把请求与取消绑死；错误态也不给钉，
  否则会出现「在钉住的卡片上点重试、结果写进了另一张卡」的串卡错乱。

**结构改动**

- `SelectionTranslationController` 由「单个 `_translationCard` 字段」（划词与 OCR 共用）改为
  管理「一张可复用的活动卡 + 至多 5 张钉住卡」，卡片按需创建、关闭时经 `Closed` 事件移出集合。
- 三个必须维持的不变式：活动卡永不处于钉住态；钉住先后序单独用 `_pinnedOrder` 记录
  （不能用卡片创建序）；`Closed` 是卡片移出集合的唯一入口。后两条对应两个真实陷阱——
  用户「钉 A → 钉 B → 取消钉住 A → 再钉 A」会让创建序与钉住序脱钩；而关掉正在接收输出的
  卡片之前若不先作废请求，迟到的流式回写会打在已关闭的窗口上（WPF 对已关闭窗口的
  `Show()` 会抛 `InvalidOperationException`，直接崩在 UI 线程）。
- 所有与某次请求绑定的回写改为捕获局部 `card` 变量并加 `IsClosed` 守卫，不再读会被
  钉住/切卡改变的 `_activeCard`；`BeginOperation()` 提到 `ShowLoadingNear()` 之前，
  否则旧请求的流式回调会晚一步失效、把上一段文字写进新卡。
- 上限驱逐与 `Esc` 取舍抽成 `LightTranslate.Core` 的 `CardPinPolicy`（纯函数），
  这是本次唯一拿到自动化覆盖的部分。
- 钉子按钮是 `ToggleButton`，样式触发器按「未选中 → 选中 → 选中+悬停/按下」由弱到强声明
  （同属性上后声明的触发器胜出）；图标 `Path` 的 `Stroke` 绑定 `AncestorType=ToggleButton`
  ——`Button` 与 `ToggleButton` 是兄弟类型，写成 `AncestorType=Button` 会让绑定静默失败、
  图标完全不渲染，且**构建期不报错**。

**构建与测试**

- Release 构建 0 警告、0 错误。
- 测试结果：Core 89 项（新增 `CardPinPolicyTests` 6 项）、Infrastructure 97 项，
  共 186/186 通过。
- 启动冒烟：`scripts/run-app.ps1` 起应用后诊断写出 `listener_started`，控制器构造函数
  改动（卡片改为按需创建）没有破坏启动。

**发布与安装验证**

- `VersionPrefix` 升到 `1.3.5`，`app.manifest` 的 `assemblyIdentity` 同步为 `1.3.5.0`。
- 安装包：`artifacts/installer/LightTranslate-Setup-1.3.5-x64.exe`，
  SHA-256 `bf251b342df548e293dbf0305f5e02b33d011ceafedeb21dc11cdbfa3fd0662a`；
  已验证安装后 `DisplayVersion` 为 `1.3.5`、`FileVersion` 为 `1.3.5.0`。
- 1.3.4 的安装包已移到 `artifacts/backup-installer/`（`build-release.ps1` 会先清空
  `artifacts/installer`，所以旧包必须在打包前手动移走）。
- `scripts/test-installer.ps1` 通过：静默安装 → 启动（进程存活且响应）→ 卸载 →
  安装目录与 `HKCU\...\Run` 项均已清理。
- 已在本机正式安装 1.3.5：启动后进程存活、响应正常，工作集约 188 MiB；
  `settings.json`／`credentials.dat`／`vocabulary.json` 三个文件的时间戳未变。

**顺带修复：两个 PowerShell 脚本被中文注释吞行**

- 起因是 `test-installer.ps1` 在未传 `-InstallerPath` 时报
  `Cannot bind argument to parameter 'LiteralPath' because it is null`。
- 根因：这两个 `.ps1` 是**无 BOM 的 UTF-8**，Windows PowerShell 5.1 按 ANSI（本机
  cp936）解码，个别中文注释行会把行尾 CRLF 当成双字节字符的尾字节吃掉，**下一行被整行
  并入注释**。用引擎自己的解析器比对「文件实际行数 vs 解析行数」可稳定检出。
- 受影响的两处（均为静默失效，无任何报错）：
  - `test-installer.ps1:19` 吞掉第 20 行的 `$installerDirectory = Join-Path ...`，
    导致未传 `-InstallerPath` 时脚本必然失败；
  - `build-release.ps1:3` 吞掉第 4 行的 `[ValidatePattern(...)]`，
    导致 `-Version` 的参数格式校验一直没生效（不一致时的显式抛错仍在，所以发布未受影响）。
- 修法：这两个文件改存为 **UTF-8 with BOM**。修后按同一方法复查全部 11 个脚本，
  实际行数与解析行数全部一致、解析错误为 0。其余脚本本次未动（仍是 no-BOM），
  后续新增中文注释行仍可能踩到同一个坑。

**本轮未人工验证**

- App 项目没有自动化测试项目，本次改动的绝大部分（多卡生命周期、钉住按钮的可见性与
  外观、`Esc` 逐张顺序、关闭与取消的语义分化、上限驱逐）**只有静态核对与构建期校验**。
  `CardPinPolicy` 的纯逻辑有单测，但「控制器是否按它执行」没有。
- 以下项目**未在真实运行中目检**（`docs/selection-capture.md` 的人工复测清单已补第 13–15 条）：
  新卡片是否稳定盖在钉住卡之上、钉住期间前台窗口是否仍不被抢焦点、`Esc` 连按的逐张顺序
  （尤其「钉 A → 钉 B → 取消钉住 A → 重新钉 A」这条会打乱创建序的路径）、钉子按钮激活态
  在深浅主题下的颜色、多显示器/不同缩放下的钉住卡缩放、托盘退出时多卡清理无异常。
- 已知残余风险（未复现）：钉住卡片让「复制译文」在划词捕获窗口期内可点，而
  `ClipboardSelectionReader` 仅凭剪贴板序列号变化判定模拟复制是否生效，理论上可能把卡片
  刚写入的译文误判为选中文字、弹出一张「译文之译文」的卡。点击卡片本身会触发
  `CancelAndHideTransientWindows()` 作废捕获，所以按现有代码路径不可达，本轮未加窄守卫。
- 真实 DeepSeek 在线响应未验证（与前几版相同；自动化测试仍只使用本机 TCP 假 HTTP 服务）。

## 1.3.6 OCR 公式转 LaTeX

**做了什么**

翻译卡片完成后多出一个「转 LaTeX」按钮：点击后把该卡片对应的**原始内容**（划词原文 /
OCR 文本 / 可选的框选截图）发给模型，返回「简体中文译文 + LaTeX 公式」的混排 Markdown
（行内 `$...$`、独立成行 `$$...$$`），在卡片底部的 LaTeX 抽屉里以等宽字体显示源码并提供
「复制 LaTeX」按钮。v1 只显示源码，不引入任何渲染依赖。

设置页新增「发送截图给视觉模型」开关，**默认关闭**。关闭时只发文字；开启后点击「转 LaTeX」
时把当次框选截图以 base64 发给当前配置的翻译服务（该模型需支持图像输入）。

> 本节的「默认关闭」已于 1.4.0 改为默认开启，并改成图像优先、OCR 文字降级为旁证。见下一节。

**结构改动**

- **不给 `TranslationMode` 加第三个值。** 仓库里有 4 处 `mode == Word ? ... : ...` 三元
  （system prompt 选择、`response_format` 开关、流式/非流式路由、卡片标题），新增枚举值会让
  它们**全部静默走段落分支**且编译器抓不到。改为独立方法
  `ITranslationService.ConvertToLatexAsync`，同时把这 4 处三元改成显式 `switch` +
  `ArgumentOutOfRangeException`。
- 新增 Core 纯逻辑：`CodeFence`（从 `WordResponseParser` 提取，两条路径共用）、
  `LatexConversionRequest`、`LatexSourcePolicy`（源选择与 2 MB 视觉预算）、
  `LatexResponsePolicy`（去围栏 + 归一）。
- `ChatCompletionRequestFactory.CreateLatexJson` 构造多模态请求体。**不复用 `CreateJson`**：
  后者第 16 行的 `ThrowIfNullOrWhiteSpace(text)` 会让「只有截图、没有文字」的公式卡片必然抛异常。
- `OcrFailureKind` 追加 `CaptureTooSmall`。此前 `ScreenCaptureService` 把「框选太小」也塞进
  `NoEnglishText`，而本次要让 `NoEnglishText` 在视觉模式下改开 LaTeX 卡片——不先消歧义的话，
  用户框 3 个像素也会弹出一张空载荷的卡片。
- 卡片新增 `LatexRow`（索引 5）+ `LatexShelf` 抽屉 + `LatexButton`，底部按钮栏 `Grid.Row`
  由 5 改 6。**行必须插在生词本行之后**：`VocabularySplitter` 是
  `ResizeBehavior="PreviousAndNext"`，插在译文行与生词本行之间会让分隔条改成调整
  「译文 ↔ LaTeX」的比例，且构建期不报错。
- 截图生命周期：`OcrCaptureController` 在 `using var image` 作用域**内**复制
  （`OcrImage.Dispose()` 清零的正是 `PngBytes` 指向的同一块数组，事后再读只会静默拿到一片
  `0x00`——base64 出来还是个合法 PNG），经控制器转交给**卡片**；卡片是最终所有者，只在
  `Closed` 时清零。控制器另用独立的 `_latexVersion` / `_latexCancellation`，绝不复用翻译
  请求的取消源（否则一次转换会作废正在流式的翻译）。
- `EnableResizingAfterLayout` 的守卫由 `CopyButton.Visibility` 改为 `_isCompletedState`：
  前者只是后者的巧合代理，换成没有译文可复制的卡片就会静默失配。
- 隐私承诺共 **5 处**（`docs/ocr.md` 两条、`TranslationCardWindow.xaml.cs:113`、
  `MainWindow.xaml` 隐私横幅、`README.md`）本轮全部改写为条件式表述，不留旧文案。

**构建与测试**

- Release 构建 0 警告、0 错误。
- 测试结果：Core 117 项（新增 28）、Infrastructure 112 项（新增 15），
  共 **229/229 通过**（1.3.5 为 186/186）。
- 新增覆盖里价值最高的两条：`LatexConversion_WithImage_SendsDataUrlOverTheWire` 用本机真实
  TCP 假服务断言**多模态请求体真的上了线**；`LatexConversion_TextOnly_SendsNoImagePart`
  断言不带截图时请求体里**不含任何图像字段**——这是隐私默认值的自动化闸门。
  另有 base64 往返逐字节相等的断言，防「读到被清零的全零数组」回归。
- 启动冒烟：直接运行 Release 产物并启用诊断，写出 `listener_started`，组合根（含两个控制器
  的新构造参数）构造正常，进程存活且响应，工作集约 223 MiB。

**本轮未人工验证**

- **视觉模型的真实输出质量完全未验证。** 能否正确产出 `$...$`/`$$...$$`、能否处理矩阵与
  分段函数、是否仍会外包一层 ```` ```latex ````、非视觉模型返回的是 400 还是 200+散文——
  全部只有本机假 HTTP 服务作证（自动化测试不得访问真实服务）。**这一条是本轮最大的未知。**
- **2 MB 视觉预算建立在一条未验证的假设上**：`HttpClient.Timeout = 30s` 是否覆盖请求体上传
  （`roadmap.md` §3.4 已列为债务）。若实际不覆盖，预算可以放宽。
- **`Windows.Media.Ocr` 分支不可达**（既有债务，`roadmap.md` §9）：EXE 安装器无 MSIX 包身份，
  本次新增的 `NoEnglishText` → LaTeX 卡片分支在这条路径上永远走不到，只有 Tesseract 路径可实测。
- **App 项目零自动化测试是既有状况**。本轮用一次性脚手架补做了一次卡片构造冒烟
  （临时工程放在 gitignore 的 `artifacts/cardsmoke`，**不属于测试套件、不随仓库交付**）：
  卡片真正的构造入口是按需创建，启动路径根本不会构造它，因此新 XAML 里的 `StaticResource`
  从没被解析过——这是本轮最可能「构建绿、一开卡片就崩」的盲区。实测结论：
  - 卡片构造成功，`SelectableLatexText` 的 `BasedOn` 与 `LatexShelf` 的样式引用全部解析；
  - `ResetAutomaticSize` 后 LaTeX 源确实被清空（新一次翻译不会带出上一张卡的源）；
  - 按钮可见性符合预期：LaTeX-only 卡片与段落卡片为 `Visible`，错误卡片为 `Collapsed`；
  - `Close()` 无异常（`ClearLatexSource` 的执行路径）。
  **仍未覆盖**：抽屉的实际外观与排版、多卡并存的源归属、`OnCardClosed` 的取消时序、
  截图是否真的被清零（托管数组清零无法观测）、`EnableResizingAfterLayout` 的 dispatcher 回调
  （脚手架没有消息循环）。这些**只有静态核对**。
- **`ScreenCaptureService` 零测试**：`CaptureTooSmall` 的消歧义没有自动化覆盖，只能靠人工回归
  （框选 3 像素仍应提示「框选范围太小。」）。
- **未做 2× 上采样**，因此不做任何「上采样能提升质量」的断言。
- **划词-OCR 回退路径未接入截图**（`TryCaptureSelectionByOcrAsync` 的 `using var image` 本可
  同样复制一份）。本轮只覆盖了 F8 框选路径，因此「转 LaTeX 时能否用截图」在两条 OCR 路径上
  不一致——这是**已实现范围之外的缺口**，不是 bug。
- **`_latexSourceText` 无法清零**：它是 `string`，与既有 `_copyText` 同级的已知局限，不要当成
  「已全部清零」。
- 真实在线响应未验证（与前几版相同）。

## 1.4.0 记住卡片尺寸与公式识别质量

两个独立的需求：设置页新增「记住翻译卡片的尺寸」；公式识别质量修复（现象是 `ŷ_i = f_θ(x_i)`
被 Tesseract 认成 `Gi = fo(xi)`，模型只在外层套了一对 `$` 就还回来）。

**根因核实（不是推测）**：用户 `settings.json` 里**没有 `latexSendScreenshot` 这个键**，
反序列化取默认 `false`，所以那次框选的截图根本没发出去。而且即使开关打开，
`BuildLatexUserContent` 仍把那段残缺文字作为第一个 content part 发过去，模型会顺着它编。

**公式质量（四项一起）**

- **视觉优先**：有截图时图像排在 content 数组**前面**，并新增
  `Core/Translation/LatexTextTrustPolicy` 判断 OCR 文字是否像正常英文散文（存在长度 ≥ 3 的
  连续拉丁字母串）。判为残缺片段时整段丢掉，改用 `LatexImageOnlyUserHint`。
  为什么是这个判据：误判成「散文」只是退回今天的行为，误判成「垃圾」却会丢掉真实原文，
  两个方向的代价不对称，所以判据刻意偏保守；`Gii = foo(xi)` 这种恰好产出长字母串的漏网
  **故意接受**，由一条 `KnownLimitation` 测试钉住，免得日后被当成 bug。
- **提示词重写**：`LatexSystemPrompt` 第 2 条展开为逐项要求（上下标含复合下标、`\hat`/`\bar`/
  `\tilde`/`\vec`、`\mathbf`/`\boldsymbol`、希腊字母、分数根号求和积分矩阵分段函数），并新增
  第 7 条明确「以图片为原文，文字只是本机 OCR 草稿，可能丢掉帽子与上下标、把 θ 认成 o」。
- **小选区自动放大**：新增 `Core/Ocr/OcrImageSizePolicy`（4000 万像素上限、20 万像素放大
  阈值、`MaximumDimension` 镜像 `OcrEngine.MaxImageDimension`）。`ScreenCaptureService` 拆成
  `CaptureScreen` / `Upscale` / `EncodePng`，面积不超阈值的框选先 2× 高质量插值再编码，
  放大后的实际宽高一并交给 `OcrImage`。Tesseract 与视觉请求同时受益。
- **开关默认打开**：`ApplicationSettings.LatexSendScreenshot` 默认改 `true`。**属性初始值只在
  JSON 缺少该键时生效**，所以旧版本显式存过 `false` 的文件保持关闭，不会被静默翻转；本机
  `settings.json` 恰好没有这个键，所以直接吃到新默认。

**结构改动**

- **`CardSizePolicy`（Core/Geometry）+ `RememberedCardSize` / `CardSizeBounds`**：纯函数，决定
  完成态卡片该用记忆尺寸还是内容自适应。存储层边界（100–4000）故意比卡片自身的 Min/Max 宽，
  避免两处数字需要同步；记忆尺寸最多占工作区的 90%——卡片不可激活、没有系统边框，一旦底部
  按钮栏被推出屏幕，用户没有任何可点的东西把它拉回来。工作区读不到时（窗口服务返回
  `default`）**跳过**工作区约束而不是把尺寸压到卡片下限，后者会静默把卡片改小。
- **复用 `ScreenSize`，没有新造类型。** 「`record struct` 的位置构造函数能否被
  System.Text.Json 正确反序列化」是本轮唯一的真未知，先用一条往返测试验证过再动手接线。
- **卡片不是设置的所有者**：`TranslationCardWindow` 构造函数收一个 `Func<RememberedCardSize>`，
  拖拽结束时经新增的 `CardResized` 事件把尺寸交给控制器，再由组合根落盘。落盘挂在
  `Thumb.DragCompleted` 而**不是** `DragDelta`——后者会让 `settings.json` 变成每秒几十次的
  随机写，且写盘失败还会弹托盘气泡。
- **生词本展开时记的是 `_collapsedCardHeight`**，不是 `Height`：否则展开态高度会成为下次的
  基准，再展开又叠一层 `DefaultVocabularyExpansion`。
- **跨所有者写冲突修复**：`MainWindow.SaveAndCloseAsync` 是拿它自己那份陈旧快照打底、再覆盖
  本页字段的，设置窗开着时拖出的尺寸会被随后的「保存设置」覆盖回旧值。新增
  `MainWindow.SyncCardSize`，由 `App.OnCardResized` 同步。
- **`ShowLatexReady` 补调 `EnableResizingAfterLayout()`**：1.3.6 漏了这一步，纯公式卡此前
  **完全不能调整大小**；默认开启视觉开关后，这条路径正是公式裁选的常见落点。
- 新增只读辅助 `WindowPlacementService.ResolveWorkAreaSizeInDips(anchor)`，不动
  `PlaceAndShow` 的 DPI 处理。
- `latex_requested` 诊断增加 `textDropped` 布尔——只记「丢没丢」，不记内容。

**构建与测试**

- Release 构建 0 警告、0 错误。
- 测试结果：Core **169** 项（1.3.6 为 117）、Infrastructure **127** 项（1.3.6 为 112），
  共 **296/296 通过**。
- 新增测试里价值最高的两条：`LatexConversion_WithFormulaGarbageAndImage_DropsOcrTextOverTheWire`
  用本机真实 TCP 假服务断言那段残缺文字**没有上线**——这是修复真的到达线上的证据；
  `SaveAndLoadAsync_RoundTripsCardSize` 是 `record struct` 反序列化可行性的闸门。
- 隐私闸门继续通过：开关关闭时请求体里不含任何图像字段。

**本轮未人工验证**

- **视觉模型的真实输出质量完全未验证**，而本轮改的正是它的输入（图像优先、丢文字、2× 放大、
  默认开启），所以此前的任何经验都不再适用。**这是本轮最大的未知**，必须以图 4 为基准复测。
- **2× 放大的收益没有度量过**：无真实视觉端点，只能说它不会突破 2 MB 预算（预算检查的是最终
  PNG 字节）。`roadmap.md` §7.2 原本主张做成可选开关、对着真实端点对照度量，本轮是自动放大，
  该主张仍未满足。A/B 办法：临时把 `OcrImageSizePolicy.MaximumUpscaleArea` 置 0 重建。
- **App 项目零自动化测试是既有状况**：`EnableResizingAfterLayout` 的 dispatcher 回调、
  `ResizeThumb_OnDragCompleted` 与最后一次 `DragDelta` 的先后、`SyncCardSize`、8 处 XAML
  `DragCompleted` 挂接、以及被放开的纯公式卡的抽屉排版——**全部只有构建验证**。
- **`ContainsProseWord` 的判据只有合成用例**：真实论文段落、全大写缩写段落、中英混排都未试过。
- **套用记忆尺寸后的重新定位观感未看**：加载态到完成态本来就会跳一下，记忆尺寸是 1100×900
  时跳得更明显。
- `Windows.Media.Ocr` 分支不可达（既有债务），只能实测 Tesseract 路径。
- 真实在线响应未验证（与前几版相同）。
