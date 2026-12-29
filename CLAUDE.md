# 轻译项目约定

面向用户的文案、开发说明和提交摘要使用简体中文。先读 [贡献指南](CONTRIBUTING.md) 和 [架构说明](docs/architecture.md)，从 [构建指南](docs/getting-started.md) 的 PowerShell 入口构建和验证。沿用相邻代码风格，不顺带重排文件。

- 保持 App 引用 Infrastructure 和 Core、Infrastructure 引用 Core 的方向。Core 无 UI 和系统互操作依赖。
- 程序版本由应用项目的 VersionPrefix 定义，更新时同步清单。安装兼容性见[发布说明](docs/release.md)。
- 避免访问真实密钥、用户文献与个人词库。日常回归使用离线入口和合成样例。涉及凭据、选区、截图、剪贴板和保存路径时要验证取消、失败和恢复。
- 诊断日志只用于本地调试，提交前检查暂存区。不要自行执行安装、清理历史、发布或推送。
