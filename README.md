# 轻译（LightTranslate）

轻译是一款面向 Windows 10 和 Windows 11 的轻量划词翻译工具。它支持在普通桌面软件中
将英文划词翻译为简体中文，也支持本地 OCR 框选；Chrome、Edge 及其内置 PDF 阅读器是
已经完成真实验证的场景。

## 当前开发状态

阶段 4 已完成实现：应用现在常驻系统托盘，具备首次引导、设置、单实例唤醒、暂停/启用
划词、DPAPI 加密 API Key、多模型配置切换、OpenAI Chat Completions 兼容翻译、SSE
流式译文、单词 JSON 释义、本地生词本、取消、重试与复制。Chrome、Edge 网页及内置
PDF 的选区链路已经验证。

划词翻译默认适用于软件禁用名单以外的全部普通应用。设置页可以按进程名维护禁用名单，
并提供 Windows Terminal、cmd、PowerShell 和 pwsh 的推荐默认值。Chrome、Edge 继续使用
已经验证的 UI Automation 选区；Obsidian、Office、记事本等其他未禁用应用使用安全
剪贴板读取，避免不稳定的可访问性提供程序拖慢目标软件。Foxit PDF Editor 不调用其
UI Automation：轻译会等待 Foxit 的多阶段复制稳定后精确取词，拖选复制仍失败时只对
鼠标划过的小区域执行本地 OCR。终端类软件不会自动发送可能中断命令的 `Ctrl+C`。应用
还提供当前用户开机自动启动选项，登录 Windows 后可静默进入系统托盘。

划词捕获只在鼠标拖选或双击选词后触发，普通单击和启动程序不会读取选区；全局输入钩子
使用独立消息线程，避免轻译内部读取变慢时阻塞其他软件。翻译标识显示在鼠标释放点旁。
翻译卡片采用紧凑标题、带柔和边框和阴影的阅读区、连续生词抽屉和固定操作区，并可按住
页头自由拖动；
翻译完成后可拖动四边或四角调整卡片大小，缩小后的长译文可在正文区域滚动查看。设置页开启
“记住翻译卡片的尺寸”后，拖出来的大小会被保留，下次打开卡片直接沿用；只记大小不记位置，
所有卡片共用同一份尺寸。界面使用
灰紫中性色、实色主按钮和克制的语义状态色；从卡片内开始的整段鼠标交互不会被误判为新的
外部划词。

较短的词或短语翻译完成后可以加入本地生词本。单词自动带入中文释义、词性和读音，短语
自动带入译文；翻译卡片底部附有默认折叠为单行标题的紧凑生词抽屉，不会挤占短句译文。
展开后可拖动译文与生词本之间的水平分隔条，调整两块区域的相对高度；重新折叠会恢复
展开前的卡片高度和译文空间。完整
生词本可从卡片或托盘右键菜单打开，支持搜索、修改词条和删除。数据只保存在
`%LocalAppData%\LightTranslate\vocabulary.json`。

除推荐终端项外，设置页会从开始菜单快捷方式、Windows App Paths 和已安装程序信息中
生成下拉菜单。菜单显示程序名称及实际进程名，选中后自动加入禁用名单；下方名单仍可
手动删除或补充未被系统登记的软件。

翻译服务支持保存多套独立配置。每套配置包含名称、API Key、Base URL、模型名、思考模式
和思考等级，可在设置页下拉切换、新建和删除；保存后当前选中的配置立即用于划词和 OCR
翻译。思考模式支持服务默认、关闭和开启，思考等级支持服务默认以及 `none`、`minimal`、
`low`、`medium`、`high`、`xhigh`、`max`。不同配置的 API Key 一并使用 Windows DPAPI
加密，旧版本的单模型设置会自动迁移为第一套默认配置。

OCR 支持默认单键全局快捷键 `F8`、托盘入口和设置页“立即框选”，不受软件禁用名单
影响；在所有显示器上框选后只在内存中截图。具备包身份且英语 Windows OCR 可用时优先使用
`Windows.Media.Ocr`，否则自动回退到随应用提供的 Tesseract 5 英文模型，不会在首次
使用时联网下载模型。

翻译卡片上还有“转 LaTeX”：把原文整理成“简体中文译文 + `$...$` 公式”的混排 Markdown，
可直接粘贴进 Obsidian、Typora 等编辑器。默认会把当次框选截图一并发给当前配置的翻译服务
以提升公式质量（需要该模型支持图片输入）；同时送出的 OCR 文字只作旁证，当它不像正常英文
散文时会被整个丢掉，避免模型照抄识别错误。设置页关闭“发送截图给视觉模型”后只发送识别出的
文字，截图不会离开本机。

详情见 `docs/selection-capture.md`、`docs/translation-service.md`
和 `docs/ocr.md`。现已提供包含 .NET 8 运行时和 Tesseract 模型的自包含 x64 EXE 安装包。

设置页、翻译卡片、生词本、划词按钮和托盘菜单采用统一的灰紫视觉系统，颜色、输入框、
按钮、列表、圆角、分隔线与焦点状态共享同一套设计令牌。图标以叠放的双语对话卡和
`A / 文` 为核心；托盘暂停态会降低饱和度并显示暂停徽章。双击托盘图标可打开设置。
图标包含 16、20、24、32、40、48、64、128 和 256 像素尺寸。

## 开发环境

- Windows 10 或 Windows 11 x64
- .NET 8 SDK
- PowerShell 5.1 或更高版本

仓库可使用项目内的 `.dotnet` SDK，也可使用系统安装的 .NET 8 SDK。

## 构建与测试

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1
```

脚本会依次执行 Restore、Release 构建和全部测试，并在任一步骤失败时返回非零退出码。

运行当前产品构建：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run-app.ps1
```

本机若没有全局安装 .NET 8 Desktop Runtime，请使用上述脚本；它会优先使用仓库内的
`.dotnet`。面向用户的安装包是自包含产物，目标电脑不需要另行安装 .NET 运行时。

生成 EXE 安装包：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-inno-setup.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

安装包和 SHA-256 文件生成到 `artifacts\installer`。发布成功后脚本会自动删除
`bin/obj`、自包含发布中间目录、CLI 缓存和已解压工具的下载包，只保留源码、离线构建
依赖、Inno Setup 与最新安装包。也可在任意一次迭代结束后手动运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\cleanup-iteration.ps1
```

安装、卸载、用户数据保留和代码签名说明见 `docs/release.md`。

首次启动可填写 API Key，也可选择“稍后设置”进入托盘。默认模型配置为：

- Base URL：`https://api.deepseek.com`
- Model：`deepseek-v4-flash`
- 思考模式：关闭
- 思考等级：服务默认（不发送）
- 流式响应：启用

在线连接测试需要用户自己的 API Key；自动化测试只使用本机假 HTTP 服务，不访问真实
DeepSeek。

OCR 快捷键可在设置页修改为 `F1`–`F11` 中的一个功能键，按一次即可触发；默认使用
`F8`。若按键已被其他程序占用，轻译会保留原快捷键并显示明确提示。

## 隐私边界

选中文字会在用户主动触发翻译后发送到用户配置的在线翻译服务。OCR 截图不会写入磁盘：它只在
内存中生成，只有在你点击卡片上的“转 LaTeX”时，当次框选的那张截图才会按“发送截图给视觉
模型”开关（默认开启）决定是否发送给当前配置的翻译服务（该模型需支持图片输入）；关闭该
开关后截图完全不离开本机，其余任何时候截图也不会被发送。应用不保存翻译历史，不加入遥测。
生词本只保存在本机，不会上传到翻译服务。API Key 由 Windows DPAPI CurrentUser 加密，
普通设置 JSON 不包含 Key。

第三方 OCR 组件与训练数据声明见 `THIRD_PARTY_NOTICES.md`。当前安装包尚未使用生产
代码签名证书；大范围公开分发前应完成可信代码签名。
