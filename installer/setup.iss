; ============================================================
; 数学试卷生成工具 v1.0.0 安装程序
; 编译: Inno Setup 6 (ISCC.exe)
; 功能: 自定义安装路径、桌面快捷方式、开始菜单快捷方式、卸载
; 图标: 多尺寸 ICO（含 256x256 PNG 压缩，保留完整分辨率）
; ============================================================

#define MyAppName "数学试卷生成工具"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "MathPaperGenerator"
#define MyAppExeName "MathPaperGenerator.exe"
#define MyAppIconName "app_icon.ico"

[Setup]
AppId={{597C40AA-97A3-43DB-AC58-A6050FCC7A8F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppIconName}
Compression=lzma2/ultra
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir=..\installer_output
OutputBaseFilename=数学试卷生成工具_安装包_v{#MyAppVersion}
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
DisableProgramGroupPage=yes
SetupIconFile={#MyAppIconName}
LZMANumBlockThreads=4

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce
Name: "startmenuicon"; Description: "创建开始菜单快捷方式"; GroupDescription: "附加图标:"; Flags: checkedonce

[Files]
Source: "app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#MyAppIconName}"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\{#MyAppIconName}"
Name: "{group}\卸载 {#MyAppName}"; Filename: "{uninstallexe}"; IconFilename: "{app}\{#MyAppIconName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon; IconFilename: "{app}\{#MyAppIconName}"
Name: "{autostartmenu}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: startmenuicon; IconFilename: "{app}\{#MyAppIconName}"

[Registry]
; 关联 .mtg 工程文件，使双击/拖拽 .mtg 能直接打开本程序
; （程序侧已支持命令行参数打开，此前缺少注册表关联导致该功能无法生效）。
; 写入 HKCU，与 PrivilegesRequired=lowest 一致，不污染系统其它用户。
;
; 用 .mtg 而不是最初的 .mpg：.mpg 是 MPEG 视频的标准扩展名，
; 注册它会让本程序与视频播放器争夺同一个扩展名（双击工程文件可能被拿去放视频）。
; 历史 .mpg 关联的清理见文件末尾的 [Code] 段。
Root: HKCU; Subkey: "Software\Classes\.mtg"; ValueType: string; ValueName: ""; ValueData: "MathPaperGenerator.Project"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Classes\MathPaperGenerator.Project"; ValueType: string; ValueName: ""; ValueData: "数学试卷工程文件"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\MathPaperGenerator.Project\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#MyAppIconName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\MathPaperGenerator.Project\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "立即运行 {#MyAppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; 不再整目录删除：避免用户把工程文件保存在安装目录时被卸载程序一并删除。
; 常规安装的文件由 Inno Setup 自动卸载，这里只清理可能的残留目录。
Type: filesandordirs; Name: "{app}\logs"
Type: dirifempty; Name: "{app}"

[Code]
{ 清掉历史版本在 .mpg 上留下的文件关联。

  旧版把 .mpg 注册为工程文件关联，而 .mpg 是 MPEG 视频的标准扩展名 ——
  升级安装后若不清掉，双击任何 .mpg 视频都会被本程序打开。

  只在「.mpg 当前指向本程序的 ProgID」时才删除：
  若用户已经把 .mpg 指给了某个播放器，那是他自己的设置、不是本程序的残留，
  必须原样保留 —— 用 [Registry] 段的 deletevalue 无法表达这个条件判断。 }
procedure CleanupLegacyMpgAssociation();
var
  Current: String;
begin
  if RegQueryStringValue(HKCU, 'Software\Classes\.mpg', '', Current) and
     (CompareText(Current, 'MathPaperGenerator.Project') = 0) then
  begin
    RegDeleteValue(HKCU, 'Software\Classes\.mpg', '');
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    CleanupLegacyMpgAssociation();
end;
