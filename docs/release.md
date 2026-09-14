# 轻译发布与安装说明

## 面向用户的安装包

发布脚本生成 `LightTranslate-Setup-<版本>-x64.exe`。它是 Windows 10/11 x64
每用户安装包，不需要管理员权限，默认安装到：

```text
%LocalAppData%\Programs\LightTranslate
```

安装器会创建开始菜单快捷方式，并可选创建桌面快捷方式。应用包含 .NET 8
运行时和 Tesseract 英文模型，目标电脑不需要另行安装 .NET，也不会在首次 OCR
时联网下载模型。

当前 EXE 安装包没有 MSIX 包身份，因此 OCR 会使用随应用提供的 Tesseract
回退引擎。需要优先使用 `Windows.Media.Ocr` 时，应在后续发布已签名的 MSIX。

## 卸载和用户数据

从 Windows“已安装的应用”卸载轻译会删除：

- 安装目录内的程序文件；
- 开始菜单和由安装器创建的桌面快捷方式；
- `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 中轻译的开机启动项。

为了支持升级和重装，卸载默认保留 `%LocalAppData%\LightTranslate`。这里包含普通
设置、本地生词本和仅当前 Windows 用户可解密的多套 DPAPI 加密 API Key。若不再使用
轻译，可在卸载后手动删除该目录。

## 构建发布包

先准备官方 Inno Setup 7 编译器：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\bootstrap-inno-setup.ps1
```

脚本只接受 Authenticode 状态有效且签名者包含 `Pyrsys B.V.` 的官方安装器。
随后运行完整发布流程：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-release.ps1
```

版本号由 `scripts/build-release.ps1` 从 `src/LightTranslate.App/LightTranslate.App.csproj`
的 `<VersionPrefix>` 读取，并传给 restore/build/test/publish 四个阶段；安装器版本号也
来自同一处。传入与 csproj 不一致的 `-Version` 会直接失败，因此改版本号只需改 csproj。
可选参数 `-Publisher`（默认 `LightTranslate`）与 `-InnoCompilerPath`。

流程会依次清理发布产物、还原依赖、构建、运行全部测试、发布自包含 win-x64
应用、编译 EXE 安装包并生成 SHA-256 文件。结果位于 `artifacts\installer`。

安装包生成成功后，发布脚本会自动调用 `scripts\cleanup-iteration.ps1`，删除可再生成的
`bin/obj`、`artifacts\publish*`、CLI 缓存、测试临时目录和已解压工具的下载包。仓库内
的 `.dotnet`、`.nuget`、`.tools\InnoSetup7`、源码、资源文件及最新安装包会保留，因此
下次迭代可以直接离线还原、构建和发布。

## 代码签名

发布脚本不会生成、读取或打包代码签名私钥。未签名安装包在其他电脑上可能触发
Microsoft Defender SmartScreen 提示。面向大范围公开分发时，应使用可信代码签名
证书分别签名应用 EXE 和安装器，并通过组织认可的安全通道保管私钥。
