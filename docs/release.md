# Windows 发布

1. 在干净的 Windows x64 工作副本按 [构建指南](getting-started.md) 完成构建和离线验证。检查本次提交、版本变动、第三方声明和安装图标。
2. 校对 [应用项目](../src/LightTranslate.App/LightTranslate.App.csproj) 中的 VersionPrefix 与 [清单](../src/LightTranslate.App/app.manifest) 的四段版本。保留 [Inno 安装脚本](../packaging/LightTranslate.iss) 的 AppId、按用户安装目录和升级约定。
3. 另备 Inno Setup 7，含简体中文语言文件和签名可验证的编译器。将环境变量 `LT_ISCC` 设为 ISCC.exe 的完整路径。确保 NuGet 可提供匹配当前 SDK 的 win-x64 运行时包。仅验证通用开发包源并不覆盖运行时包。

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1 -PreserveArtifacts -InnoCompilerPath "$env:LT_ISCC"
```

脚本先验证版本、还原与测试，再执行自包含发布和 Inno 编译。安装包和 SHA-256 清单位于 artifacts 下的版本目录。若存在同名输出，会创建带时间戳的新目录。开发项目锁定的依赖与指定 Windows 运行时的还原分别处理。发布后核对 Git 状态和依赖版本。

## 发布前人工验收

- 在可回滚的测试机安装和升级，检查配置读取、旧文献、托盘退出、快捷键冲突和卸载。不要在个人主力机运行 [安装测试](../scripts/test-installer.ps1)。
- 在无真实凭据的环境验证安装包内的示例、OCR 模型和许可证。保持 [第三方声明](../THIRD_PARTY_NOTICES.md) 完整。
- 另行核实签名、依赖风险和分发授权。CI 不自动发布，不提交二进制、日志和离线依赖包。

## 独立入口

[bootstrap-inno-setup.ps1](../scripts/bootstrap-inno-setup.ps1) 是可选的安装工具。先检查下载源、签名及本机环境。[BabelDocRepair.iss](../packaging/BabelDocRepair.iss) 需要另备 PayloadDir、KitDir 和 AppVersion，不属于常规构建。未核实来源的离线包不随仓库分发。

[清理脚本](../scripts/cleanup-iteration.ps1) 仍由旧发布路径调用。不要在唯一工作副本执行，也不要把产物目录当成唯一备份。
