# 配置和本地数据

## 模型配置

在轻译设置中添加服务地址、模型名和密钥，选择要使用的翻译配置。地址需要兼容 Chat Completions。部分服务不支持思考参数，遇到参数错误可先使用服务默认值。常规翻译、公式转换和精校配置的选择逻辑见 [SettingsSnapshot.cs](../src/LightTranslate.Infrastructure/Settings/SettingsSnapshot.cs)。未单独选定后两者时，使用当前翻译配置。

打开 PDF 与智能分类不会调用外部大模型。翻译、精校、提问等在线操作会把相应内容交给所选服务。段落翻译可能附带标题、小节及命中术语。选中即译会改变提交时机，敏感论文建议关闭。公式转换可附带截图，使用前检查截图选项和服务端数据政策。

## 本机存储

默认位置为当前用户的 LocalAppData 下的 LightTranslate 文件夹。请勿将它复制到代码仓库。

| 文件 | 内容 |
| --- | --- |
| settings.json | 模型与程序配置 |
| credentials.dat | Windows 当前用户保护的服务密钥 |
| vocabulary.json | 生词本，按私人数据处理 |
| Studies | 文献索引、进度、批注、研究笔记和版本 |
| tools | 可选 BabelDOC 运行环境和缓存 |

本机存档会记住 PDF 位置与内容摘要。保存研读文件不会代替备份原件。跨账号迁移前，在原账户确认 Word、PDF 或 Markdown 导出可用。导出文件可能含论文摘录与评论，需要单独保护。

## 可选进程环境变量

[环境示例](../.env.example) 只列变量名。程序不自动解析 .env。

- LIGHTTRANSLATE_BABELDOC 指定可选的 BabelDOC 可执行文件候选路径。内置阅读、OCR 和页边译注不需要它。
- LIGHTTRANSLATE_DIAGNOSTICS_PATH 指定本机技术诊断输出位置。留空关闭，调试时使用独立目录，分享前先脱敏。

默认快捷键为 F8 框选 OCR、F9 中译英、Ctrl+Alt+D 文档翻译、Ctrl+Alt+Q 划词直译。实际值以个人设置为准。划词可切换工具栏、图标或仅快捷键。OCR 后可先取字核对。翻译卡片中可将词条收录至生词本。

划词卡片会显示等待时间。点“停止”可保留已收到的部分译文，方便复制或重试。按 Esc 则关闭卡片。服务长时间只有空的保活消息时，轻译会按空闲时限结束等待。重试会重新提交请求。
