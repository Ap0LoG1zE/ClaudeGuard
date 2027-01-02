#define Stage "..\dist\setup-stage"
[Setup]
AppId=Ap0LoG1zE.ClaudeGuard
AppName=ClaudeGuard
AppVersion=0.4.2
VersionInfoVersion=0.4.2.0
AppPublisher=Ap0LoG1zE
AppPublisherURL=https://github.com/Ap0LoG1zE/ClaudeGuard
DefaultDirName={localappdata}\Programs\ClaudeGuard
DisableDirPage=no
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64
ArchitecturesInstallIn64BitMode=x64
MinVersion=10.0
OutputDir=..\dist
#ifdef Smoke
OutputBaseFilename=ClaudeGuard-Smoke
Uninstallable=no
UsePreviousAppDir=no
#else
OutputBaseFilename=ClaudeGuard-0.4.2-win-x64-Setup
#endif
SetupIconFile=..\assets\claude-white.ico
UninstallDisplayIcon={app}\ClaudeGuard.exe
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
AllowNetworkDrive=no
AllowUNCPath=no
AllowNoIcons=yes
SetupLogging=yes
[Languages]
Name: "zh"; MessagesFile: "..\dist\setup-tools\zh.isl"
[Messages]
FinishedLabel=安装完成。请先编辑 runtime\settings.json 中的节点、出口和网卡，并核对 runtime\config.json。保存工作并退出目标程序后，再打开 ClaudeGuard。
FinishedLabelNoIcons=安装完成。请先核对 runtime\settings.json 和 runtime\config.json，再启动 ClaudeGuard。
[Tasks]
Name: "desktopicon"; Description: "创建桌面快捷方式"
Name: "guardlaunch"; Description: "创建 Claude、Codex 和已安装的 Antigravity 专用桌面快捷方式（先检查防护再启动）"
[Files]
#ifdef Offline
Source: "..\dist\setup-tools\mihomo.zip"; Flags: dontcopy nocompression
Source: "..\dist\setup-tools\prox.exe"; DestName: "ProxiFyre-setup.exe"; Flags: dontcopy nocompression
#endif
Source: "{#Stage}\Prepare.exe"; Flags: dontcopy
Source: "..\docs\transparent.example.json"; Flags: dontcopy
Source: "..\docs\environment.example.json"; Flags: dontcopy
Source: "{#Stage}\bin\ClaudeGuard.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Stage}\empty"; DestDir: "{app}"; DestName: "ClaudeGuard.portable"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "{#Stage}\empty"; DestDir: "{app}"; DestName: "ClaudeGuard.initial"; Check: FreshService
Source: "{tmp}\mihomo.exe"; DestDir: "{app}\Mihomo-B"; Flags: external ignoreversion
Source: "{tmp}\settings.json"; DestDir: "{app}\runtime"; Flags: external onlyifdoesntexist uninsneveruninstall
Source: "{tmp}\config.json"; DestDir: "{app}\runtime"; Flags: external onlyifdoesntexist uninsneveruninstall
Source: "..\README.md"; DestDir: "{app}"
Source: "..\CHANGELOG.md"; DestDir: "{app}"
Source: "..\assets\claudeguard.png"; DestDir: "{app}\assets"
Source: "..\LICENSE"; DestDir: "{app}"
Source: "..\docs\WINDOWS_TRANSPARENT.md"; DestDir: "{app}\docs"
Source: "..\docs\TROUBLESHOOTING.md"; DestDir: "{app}\docs"
Source: "..\scripts\watch-desktop-proxy.ps1"; DestDir: "{app}\scripts"
Source: "..\skills\claude-local-env\*"; DestDir: "{app}\skills\claude-local-env"; Flags: recursesubdirs
Source: "{tmp}\Claude.ico"; DestDir: "{app}\Icons"; Flags: external skipifsourcedoesntexist ignoreversion
Source: "..\assets\Codex-white-tile.ico"; DestDir: "{app}\Icons"; Flags: ignoreversion
#ifdef Smoke
#define LinkDir "{app}"
#else
#define LinkDir "{userdesktop}"
#endif
[Icons]
Name: "{#LinkDir}\Claude (Guard)"; Filename: "{app}\ClaudeGuard.exe"; Parameters: "--launch claude"; WorkingDir: "{app}"; IconFilename: "{code:LaunchIcon|Claude}"; Tasks: guardlaunch
Name: "{#LinkDir}\Antigravity (Guard)"; Filename: "{app}\ClaudeGuard.exe"; Parameters: "--launch antigravity"; WorkingDir: "{app}"; IconFilename: "{localappdata}\Programs\antigravity\Antigravity.exe"; Tasks: guardlaunch; Check: HasAntigravity
Name: "{#LinkDir}\Codex (Guard)"; Filename: "{app}\ClaudeGuard.exe"; Parameters: "--launch codex"; WorkingDir: "{app}"; IconFilename: "{app}\Icons\Codex-white-tile.ico"; Tasks: guardlaunch
#ifndef Smoke
Name: "{userprograms}\ClaudeGuard"; Filename: "{app}\ClaudeGuard.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\ClaudeGuard"; Filename: "{app}\ClaudeGuard.exe"; WorkingDir: "{app}"; Tasks: desktopicon
#endif
[UninstallRun]
Filename: "{app}\ClaudeGuard.exe"; Parameters: "--remove-code-gate"; Flags: runhidden; RunOnceId: "RemoveCodeGate"

[Code]
const
  ServiceKey = 'SYSTEM\CurrentControlSet\Services\ProxiFyreService';
  ProxyHash = '95e27f766e74686f3787760a3e668534f399dba19e3db8e1375aaa8a3ba99c7b';
  CoreHash = 'a8d1ed596cf647bcc6075a4b277c75b5a11335e4c8d894efc3d663c412f99da1';
var
  Downloads: TDownloadWizardPage;
  Provisioned: Boolean;

procedure InitializeWizard;
begin
  Downloads := CreateDownloadPage('准备 ClaudeGuard', '从官方发布页下载组件并核对 SHA-256', nil);
end;

function HasAntigravity: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Programs\antigravity\Antigravity.exe'));
end;

function LaunchIcon(Name: String): String;
begin
  Result := ExpandConstant('{app}\Icons\') + Name + '.ico';
  if not FileExists(Result) then Result := ExpandConstant('{app}\ClaudeGuard.exe');
end;

function FreshService: Boolean;
begin
  Result := Provisioned and not FileExists(ExpandConstant('{commonpf64}\ProxiFyre\app-config.json'));
end;

function ServiceReady: Boolean;
var
  Path: String;
  Version: Int64;
begin
  Result := False;
  if not RegQueryStringValue(HKLM64, ServiceKey, 'ImagePath', Path) then exit;
  if CompareText(RemoveQuotes(Path), ExpandConstant('{commonpf64}\ProxiFyre\ProxiFyre.exe')) <> 0 then exit;
  if not GetPackedVersion(RemoveQuotes(Path), Version) then exit;
  Result := (ComparePackedVersion(Version, PackVersionComponents(2,13,1,0)) >= 0) and
    RegKeyExists(HKLM64, 'SYSTEM\CurrentControlSet\Services\ndisrd');
end;

// A pre-existing service without configuration might belong to another application.
function RecoveryAction(HasPolicy, HasMarker, Confirmed: Boolean): Integer;
begin
  if HasPolicy then Result := 0
  else if HasMarker or Confirmed then Result := 1
  else Result := 2;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Missing: Boolean;
  Recovery: Integer;
  Temp, Bundle, Arguments: String;
begin
  Result := '';
  Provisioned := False;
  Temp := ExpandConstant('{tmp}');
  Bundle := Temp + '\ProxiFyre-setup.exe';
  Missing := not RegKeyExists(HKLM64, ServiceKey);
#ifdef Smoke
  if Missing then RaiseException('Smoke test requires preinstalled ProxiFyre');
#endif
  if (not Missing) and (not ServiceReady) then begin
    Result := '现有 ProxiFyre 路径、版本或驱动不兼容。请先检查该服务，安装程序不会替换它。';
    exit;
  end;
  if FileExists(ExpandConstant('{app}\ClaudeGuard.exe')) and not FileExists(ExpandConstant('{app}\ClaudeGuard.portable')) then begin
    Result := '请为便携配置选择独立的 ClaudeGuard 安装目录。';
    exit;
  end;
  if not Missing then begin
    Recovery := RecoveryAction(FileExists(ExpandConstant('{commonpf64}\ProxiFyre\app-config.json')),
      FileExists(ExpandConstant('{app}\ClaudeGuard.initial')), False);
    if Recovery = 2 then begin
      if SuppressibleMsgBox('检测到兼容的 ProxiFyre 服务，但没有服务策略。上次安装可能已中断。' + #13#10 +
          '仅在确认服务专供 ClaudeGuard 使用时选择“是”。首次启动时将申请授权创建策略，不覆盖已有文件。是否继续恢复？',
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) <> IDYES then begin
        Result := '未确认服务归属，已停止恢复。请核实后用交互安装重试。';
        exit;
      end;
      Recovery := RecoveryAction(False, False, True);
    end;
    Provisioned := Recovery = 1;
  end;
#ifdef Smoke
  if (RecoveryAction(True, True, True) <> 0) or (RecoveryAction(True, False, False) <> 0)
    or (RecoveryAction(False, True, False) <> 1) or (RecoveryAction(False, False, True) <> 1)
    or (RecoveryAction(False, False, False) <> 2) then RaiseException('Invalid recovery decision');
#endif
#ifndef Offline
  Downloads.Clear;
  Downloads.Add('https://github.com/MetaCubeX/mihomo/releases/download/v1.19.36/mihomo-windows-amd64-v1-v1.19.36.zip','mihomo.zip',CoreHash);
  if Missing then
    Downloads.Add('https://github.com/wiresock/proxifyre/releases/download/v2.13.1/ProxiFyre-2.13.1-win-x64-setup.exe','ProxiFyre-setup.exe',ProxyHash);
  Downloads.Show;
#endif
  try
    try
#ifdef Offline
      ExtractTemporaryFile('mihomo.zip');
      if CompareText(GetSHA256OfFile(Temp + '\mihomo.zip'), CoreHash) <> 0 then RaiseException('Mihomo 校验失败');
      if Missing then ExtractTemporaryFile('ProxiFyre-setup.exe');
#else
      Downloads.Download;
#endif
      ExtractTemporaryFile('Prepare.exe');
      ExtractTemporaryFile('transparent.example.json');
      ExtractTemporaryFile('environment.example.json');
      Arguments := AddQuotes(ExpandConstant('{app}'));
      if not Exec(Temp + '\Prepare.exe', Arguments, Temp, SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then begin
        if Code = 11 then Result := '请先为当前用户安装正式版 Claude Desktop x64，再重试。'
        else Result := '准备组件失败，代码 ' + IntToStr(Code);
        exit;
      end;
      if Missing then begin
        if FileExists(ExpandConstant('{commonpf64}\ProxiFyre\app-config.json')) then begin
          Result := '检测到旧的 ProxiFyre 策略。请先确认服务归属和配置。';
          exit;
        end;
        if (CompareText(GetSHA256OfFile(Bundle), ProxyHash) <> 0) then RaiseException('ProxiFyre 校验失败');
        if not ShellExec('open',Bundle,'/install /passive /norestart',Temp,SW_SHOW,ewWaitUntilTerminated,Code)
          or ((Code <> 0) and (Code <> 3010)) then begin
          Result := 'ProxiFyre 安装未完成，代码 ' + IntToStr(Code);
          exit;
        end;
        NeedsRestart := Code = 3010;
        Provisioned := True;
        if not ServiceReady then Result := '未检测到专用服务或驱动。请重启系统后复查。';
      end;
    except
      Result := GetExceptionMessage;
    end;
  finally
#ifndef Offline
    Downloads.Hide;
#endif
  end;
end;

function UpdateReadyMemo(Space, NewLine, A, B, C, D, E, F: String): String;
begin
  Result := B + NewLine + F + NewLine + NewLine + '安装 Guard 和专用 Mihomo。请选用仅你自己可写的目录，并退出旧版 Guard。' +
    NewLine + NewLine + '在线版需要联网下载组件。缺少专用服务时会调用 ProxiFyre 官方安装包，安装系统服务、网络驱动及所需运行库，可能要求管理员权限或重启。已有服务必须专供 Guard 使用。' +
    NewLine + NewLine + '首次运行 Guard 可能写入常驻出站封锁。卸载会保留配置、用户文件、服务、驱动和防火墙规则。';
end;
