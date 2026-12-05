#define MyAppName "清览"
#define MyAppExeName "Qinglan.exe"
#define MyAppVersion "0.7.0"
#define MyAppPublisher "MaxFantastic"
#define MyAppURL "https://github.com/MaxFantastic/qinglan"

[Setup]
AppId={{B39E7C4E-8E94-4A28-9B61-2C6A1D7E9F42}}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\Qinglan
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\AppIcon.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName} {#MyAppVersion}
CloseApplications=yes
RestartApplications=no
Compression=lzma2/max
SolidCompression=yes
OutputDir=..\artifacts\release
OutputBaseFilename=Qinglan-{#MyAppVersion}-Win11-x64-Setup
VersionInfoVersion={#MyAppVersion}.0
VersionInfoProductName={#MyAppName}
VersionInfoDescription={#MyAppName} Windows 11 x64 安装程序

[Languages]
Name: "chinesesimp"; MessagesFile: "compiler:Default.isl"

[Messages]
SetupWindowTitle=安装 - {#MyAppName} {#MyAppVersion}
WelcomeLabel1=欢迎使用 {#MyAppName} {#MyAppVersion} 安装向导
WelcomeLabel2=这将在您的计算机上安装 {#MyAppName}（Windows 11 x64 本地图片查看器）。%n%n安装程序自带完整运行库、示例图片与说明文档；建议在继续前关闭正在运行的清览窗口。
FinishedHeadingLabel=已完成 {#MyAppName} 安装
FinishedLabelNoIcons=安装程序已将 {#MyAppName} 安装在您的计算机上。
FinishedLabel=安装程序已将 {#MyAppName} 安装在您的计算机上。您可以通过快捷方式启动清览。
ClickFinish=单击“完成”退出安装向导。

[CustomMessages]
chinesesimp.AdditionalIcons=附加快捷方式:
chinesesimp.CreateDesktopIcon=创建桌面快捷方式(&D)
chinesesimp.LaunchProgram=立即运行 {#MyAppName}

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\artifacts\publish\Qinglan.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\CHANGELOG.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\源码说明.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\*"; DestDir: "{app}\docs"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\third-party-licenses\*"; DestDir: "{app}\third-party-licenses"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\samples\示例图片\*"; DestDir: "{app}\示例图片"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\artifacts\samples\动图示例\*"; DestDir: "{app}\动图示例"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram}"; Flags: nowait postinstall skipifsilent