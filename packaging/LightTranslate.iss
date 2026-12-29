; AppVersion 由 scripts\build-release.ps1 以 /DAppVersion= 传入，该值来自
; LightTranslate.App.csproj 的 VersionPrefix。此处刻意不提供默认值：
; 一个与程序集不同的兜底版本号会静默产出错误版本的安装包。
#ifndef AppVersion
  #error AppVersion is required; build through scripts\build-release.ps1
#endif

#ifndef Publisher
  #define Publisher "LightTranslate"
#endif

#ifndef PublishDir
  #define PublishDir "..\artifacts\publish\win-x64"
#endif

[Setup]
AppId={{5D33E40B-7873-4A27-AF0A-FF1BD5130F51}
AppName=轻译
AppVersion={#AppVersion}
AppVerName=轻译 {#AppVersion}
AppPublisher={#Publisher}
AppPublisherURL=https://github.com/
VersionInfoVersion={#AppVersion}
VersionInfoCompany={#Publisher}
VersionInfoDescription=轻译安装程序
VersionInfoProductName=轻译
VersionInfoProductVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\LightTranslate
DefaultGroupName=轻译
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
WizardStyle=modern
WizardSizePercent=110
SetupIconFile=..\src\LightTranslate.App\Assets\LightTranslate.ico
UninstallDisplayIcon={app}\LightTranslate.exe
OutputDir=..\artifacts\installer
OutputBaseFilename=LightTranslate-Setup-{#AppVersion}-x64
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
ChangesAssociations=no
ChangesEnvironment=no
UsePreviousAppDir=yes
UsePreviousGroup=yes
UsePreviousTasks=yes
AllowNoIcons=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加快捷方式："; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\轻译"; Filename: "{app}\LightTranslate.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\轻译"; Filename: "{app}\LightTranslate.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\LightTranslate.exe"; Description: "启动轻译"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent

[Code]
const
  StartupRegistryKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  StartupValueName = 'LightTranslate';

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    RegDeleteValue(HKCU, StartupRegistryKey, StartupValueName);
end;
