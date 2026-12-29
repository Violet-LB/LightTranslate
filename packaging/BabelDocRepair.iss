; 只把离线资源和向导临时展开。保存的轻译设置和文献库不在安装范围内。
#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef KitDir
  #error KitDir is required
#endif
#ifndef AppVersion
  #error AppVersion is required
#endif
[Setup]
AppName=轻译 · BabelDOC 独立修复工具
AppVersion={#AppVersion}
AppVerName=轻译 · BabelDOC 安装与修复
AppPublisher=LightTranslate
VersionInfoVersion={#AppVersion}
VersionInfoDescription=轻译 BabelDOC 离线安装与修复
VersionInfoProductName=轻译 BabelDOC 修复工具
SetupIconFile=..\src\LightTranslate.App\Assets\LightTranslate.ico
OutputBaseFilename=BabelDOC-Repair-{#AppVersion}-x64
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=no
RestartApplications=no
DisableWelcomePage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
DisableProgramGroupPage=yes
UsePreviousLanguage=no
SetupLogging=no
WizardStyle=modern
Compression=lzma2/fast
SolidCompression=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{tmp}\reader"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#KitDir}\wheelhouse\*.whl"; DestDir: "{tmp}\reader\engine-kit\wheelhouse"; Flags: ignoreversion nocompression
Source: "{#KitDir}\python.tar.gz"; DestDir: "{tmp}\reader\engine-kit"; Flags: ignoreversion nocompression
Source: "{#KitDir}\offline_assets_*.zip"; DestDir: "{tmp}\reader\engine-kit"; Flags: ignoreversion nocompression
Source: "{#KitDir}\sources.txt"; DestDir: "{tmp}\reader\engine-kit"; Flags: ignoreversion
[Run]
Filename: "{tmp}\reader\LightTranslate.exe"; WorkingDir: "{tmp}\reader"; Parameters: "--babeldoc-kit"; StatusMsg: "正在准备离线安装向导…"; Flags: waituntilterminated

