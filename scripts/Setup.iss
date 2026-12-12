#define ManagerName "ChatGPT Desktop Manager"
#define ManagerExe "ChatGPTDesktopManager.App.exe"
#define InstallDirectory "{commonpf64}\" + ManagerName
#define ProtocolKey "Software\Classes\dreamskin"

[Setup]
AppId={{E5793165-83CC-413E-B857-4D4869005FFD}
AppName={#ManagerName}
AppVersion={#ManagerVersion}
AppPublisher={#ManagerName}
AppPublisherURL=https://github.com/SMYQH/ChatGPTDesktopManager
DefaultDirName={#InstallDirectory}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
DefaultGroupName={#ManagerName}
UninstallDisplayIcon={app}\{#ManagerExe}
SetupIconFile=..\src\ChatGPTDesktopManager.App\Assets\AppIcon.ico
VersionInfoVersion={#ManagerVersion}
VersionInfoProductName={#ManagerName}
OutputBaseFilename=Setup
PrivilegesRequired=admin
ArchitecturesAllowed=x64os or arm64
ArchitecturesInstallIn64BitMode=x64os or arm64
MinVersion=10.0.19044
WizardStyle=modern dynamic
Compression=lzma2/normal
SolidCompression=yes
AppMutex=ChatGPTDesktopManager.IsRunning
RestartApplications=no
ChangesAssociations=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "zh"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[CustomMessages]
en.InvalidInstallDirectory=Install ChatGPT Desktop Manager in its default Program Files directory.
zh.InvalidInstallDirectory=请将 ChatGPT Desktop Manager 安装到 Program Files 中的默认目录。
en.LinkedInstallDirectory=The installation directory is a link. Choose an installation without a redirected directory.
zh.LinkedInstallDirectory=安装目录是链接。请使用未重定向的安装目录。

[Files]
Source: "{#PayloadDirectory}\x64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: not IsArm64
Source: "{#PayloadDirectory}\arm64\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: IsArm64

[Icons]
Name: "{group}\{#ManagerName}"; Filename: "{app}\{#ManagerExe}"; WorkingDir: "{app}"

[Registry]
Root: HKLM; Subkey: "Software\ChatGPTDesktopManager"; ValueType: string; ValueName: "InstallPath"; ValueData: "{app}"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM; Subkey: "{#ProtocolKey}"; ValueType: string; ValueData: "URL:Dream Skin Theme"; Check: RegisterThemeProtocol
Root: HKLM; Subkey: "{#ProtocolKey}"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Check: RegisterThemeProtocol
Root: HKLM; Subkey: "{#ProtocolKey}\shell\open\command"; ValueType: string; ValueData: """{app}\{#ManagerExe}"" ""----ms-protocol:%1"""; Check: RegisterThemeProtocol

[Run]
Filename: "{app}\{#ManagerExe}"; WorkingDir: "{app}"; Flags: nowait runasoriginaluser; Check: IsManagerUpdate

[UninstallRun]
Filename: "{app}\{#ManagerExe}"; Parameters: "--remove-manager-schedules"; WorkingDir: "{app}"; Flags: runhidden; RunOnceId: "RemoveManagerSchedules"

[Code]
var
  ShouldRegisterThemeProtocol: Boolean;
  ManagerUpdate: Boolean;

function IsManagerUpdate: Boolean;
begin
  Result := ManagerUpdate;
end;

function InitializeSetup: Boolean;
var
  Token: String;
  I: Integer;
begin
  Result := True;
  Token := ExpandConstant('{param:ManagerUpdate|}');
  if Token = '' then Exit;
  Result := False;
  if Length(Token) <> 32 then Exit;
  for I := 1 to Length(Token) do
    if Pos(Token[I], '0123456789abcdef') = 0 then Exit;

  { Acknowledge elevation before the manager exits. Keep the normal AppMutex check as a second guard. }
  CreateMutex('ChatGPTDesktopManager.Update.' + Token);
  for I := 1 to 300 do
  begin
    if not CheckForMutexes('ChatGPTDesktopManager.IsRunning') then
    begin
      ManagerUpdate := True;
      Result := True;
      Exit;
    end;
    Sleep(100);
  end;
end;

function GetFileAttributesW(FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function OwnsThemeProtocol: Boolean;
var
  Command: String;
begin
  Result := RegQueryStringValue(HKLM64, '{#ProtocolKey}\shell\open\command', '', Command)
    and (CompareText(Command, '"' + ExpandConstant('{app}\{#ManagerExe}') + '" "----ms-protocol:%1"') = 0);
end;

function RegisterThemeProtocol: Boolean;
begin
  Result := ShouldRegisterThemeProtocol;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Attributes: LongWord;
begin
  Result := '';
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{#InstallDirectory}')) <> 0 then
  begin
    Result := CustomMessage('InvalidInstallDirectory');
    Exit;
  end;

  Attributes := GetFileAttributesW(ExpandConstant('{app}'));
  if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then
  begin
    Result := CustomMessage('LinkedInstallDirectory');
    Exit;
  end;

  ShouldRegisterThemeProtocol := not RegKeyExists(HKLM64, '{#ProtocolKey}') or OwnsThemeProtocol;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and OwnsThemeProtocol then
  begin
    RegDeleteValue(HKLM64, '{#ProtocolKey}\shell\open\command', '');
    RegDeleteKeyIfEmpty(HKLM64, '{#ProtocolKey}\shell\open\command');
    RegDeleteKeyIfEmpty(HKLM64, '{#ProtocolKey}\shell\open');
    RegDeleteKeyIfEmpty(HKLM64, '{#ProtocolKey}\shell');
    RegDeleteValue(HKLM64, '{#ProtocolKey}', 'URL Protocol');
    RegDeleteValue(HKLM64, '{#ProtocolKey}', '');
    RegDeleteKeyIfEmpty(HKLM64, '{#ProtocolKey}');
  end;
end;
