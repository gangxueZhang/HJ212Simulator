#define AppName "HJ 212 现场机模拟器"
#define AppVersion "1.0.0"
#define AppPublisher "HJ212 Simulator"
#define AppExe "HJ212Simulator.exe"

[Setup]
AppId={{A1B2C3D4-E5F6-4789-9ABC-DEF012345678}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher={#AppPublisher}
DefaultDirName={autopf}\HJ212Simulator
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
OutputDir=..\..\publish\installer
OutputBaseFilename=HJ212Simulator-setup-{#AppVersion}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
LicenseFile=

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "其他快捷方式:"

[Files]
Source: "..\..\publish\win-x64\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "立即运行"; Flags: nowait postinstall skipifsilent
