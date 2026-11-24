; SnapFusion Windows installer (Inno Setup 6).
; Build with scripts/Build-Installer.ps1, or directly:
;   ISCC.exe /DAppVersion=1.0.2-ux.4 installer\SnapFusion.iss
; Optional defines: PackageRoot, OutputDir, SetupIcon, VersionInfoVersion.

#ifndef AppVersion
  #define AppVersion "1.0.2-ux.4"
#endif
#ifndef PackageRoot
  #define PackageRoot "..\artifacts\packages\SnapFusion-" + AppVersion + "-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts\packages"
#endif
#ifndef SetupIcon
  #define SetupIcon "..\src\SnapFusion.App\Assets\SnapFusion.ico"
#endif
#ifndef VersionInfoVersion
  #define VersionInfoVersion "1.0.2.0"
#endif

#define AppName "SnapFusion"
#define AppExeName "SnapFusion.exe"
#define AppPublisher "zhang-junxiong"
#define AppUrl "https://github.com/zhang-junxiong/SnapFusion"
#define ReleasesUrl "https://github.com/zhang-junxiong/SnapFusion-Releases"

[Setup]
; A stable AppId keeps upgrades in place and lets the uninstaller be found again.
AppId={{A7E1C4F2-3B6D-4C58-9E71-2D5A8B0F6C34}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#ReleasesUrl}/releases
VersionInfoVersion={#VersionInfoVersion}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} {#AppVersion} 安装程序
VersionInfoProductName={#AppName}
; Must be numeric, so the display version 1.0.2-ux.4 maps to 1.0.2.4 here.
VersionInfoProductVersion={#VersionInfoVersion}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
; SnapFusion is a portable, per-user application (config lives in %LOCALAPPDATA%\SnapFusion),
; so a per-user install avoids UAC. Administrators can still pick an all-users install.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=SnapFusion-{#AppVersion}-win-x64-setup
SetupIconFile={#SetupIcon}
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName} {#AppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
AllowNoIcons=yes
DisableWelcomePage=no
; No AppMutex here: the tray app cannot be closed by a plain OK/Cancel prompt, and
; AppMutex would abort unattended (/VERYSILENT) installs. PrepareToInstall below asks
; first and then closes the running instance gracefully, falling back to taskkill /F.
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "chinesesimplified"; MessagesFile: "Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"; GroupDescription: "附加任务："; Flags: unchecked

[Files]
Source: "{#PackageRoot}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "截图、标注与录屏工具"
Name: "{group}\卸载 {#AppName}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Comment: "截图、标注与录屏工具"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExeName}"; Description: "立即启动 {#AppName}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The install directory only holds program files; user data lives in %LOCALAPPDATA%\SnapFusion.
Type: dirifempty; Name: "{app}"

[Code]
const
  UninstallKeepDataPrompt = '是否同时删除 SnapFusion 的本地数据？' + #13#10 + #13#10 +
    '包括设置、截图历史、录制文件与更新缓存（%LOCALAPPDATA%\SnapFusion）。' + #13#10 +
    '选择“否”会保留这些数据，重新安装后可以继续使用。';

function ProcessImageRunning(const ImageName: string): Boolean;
var
  TempFile: string;
  ResultCode: Integer;
  Output: AnsiString;
begin
  Result := False;
  TempFile := ExpandConstant('{tmp}\snapfusion-tasklist.txt');
  if Exec(ExpandConstant('{cmd}'),
    '/c tasklist /FI "IMAGENAME eq ' + ImageName + '" /NH /FO CSV > "' + TempFile + '"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if LoadStringFromFile(TempFile, Output) then
      Result := Pos(Lowercase(ImageName), Lowercase(String(Output))) > 0;
    DeleteFile(TempFile);
  end;
end;

function SnapFusionRunning: Boolean;
begin
  Result := ProcessImageRunning('SnapFusion.exe') or
    ProcessImageRunning('SnapFusion.Worker.exe') or
    ProcessImageRunning('SnapFusion.Recording.Worker.exe');
end;

procedure KillImage(const ImageName: string; Force: Boolean);
var
  ResultCode: Integer;
  Params: String;
begin
  Params := '/IM ' + ImageName;
  if Force then
    Params := Params + ' /F';
  Exec(ExpandConstant('{sys}\taskkill.exe'), Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

procedure StopSnapFusion;
begin
  { Ask the main window to close first so the app can persist its settings. }
  KillImage('SnapFusion.exe', False);
  Sleep(2500);
  if SnapFusionRunning then
  begin
    KillImage('SnapFusion.Recording.Worker.exe', True);
    KillImage('SnapFusion.Worker.exe', True);
    KillImage('SnapFusion.exe', True);
    Sleep(1200);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not SnapFusionRunning then
    Exit;
  { IDYES default: an unattended install must be able to close the running app. }
  if SuppressibleMsgBox('SnapFusion 正在运行，安装前需要先关闭它。' + #13#10 + #13#10 +
      '点击“是”立即关闭并继续安装；点击“否”返回，请手动退出 SnapFusion（托盘图标右键退出）后重试。',
      mbConfirmation, MB_YESNO, IDYES) = IDYES then
    StopSnapFusion
  else
    Result := '请先退出 SnapFusion 再安装。';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    { SuppressibleMsgBox, not MsgBox: during /VERYSILENT the last argument decides the
      answer. MsgBox would ignore MB_DEFBUTTON2 and return Yes, silently wiping user data. }
    if SuppressibleMsgBox(UninstallKeepDataPrompt, mbConfirmation, MB_YESNO, IDNO) = IDYES then
      DelTree(ExpandConstant('{localappdata}\SnapFusion'), True, True, True);
  end;
end;
