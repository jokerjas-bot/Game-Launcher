; Installer für den Game Launcher. Wird von tools/Build-Release.ps1 aufgerufen,
; das Version, Quell- und Zielordner übergibt.

#define AppName "Game Launcher"
#define AppExe "GameLauncher.exe"

[Setup]
AppId={{6E0B2C0B-8D57-4C39-9D0A-5B3B4F0E7A41}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
; Nur für das eigene Benutzerkonto, deshalb ohne Administratorrechte
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=GameLauncher-Setup-{#AppVersion}
SetupIconFile=..\src\GameLauncher.App\Assets\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; Das übernimmt CloseLauncher, weil der Launcher auch ohne Fenster im Infobereich läuft
CloseApplications=no

[Languages]
Name: "german"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[InstallDelete]
; Programmdateien einer älteren Version, die es in der neuen nicht mehr gibt
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
; Nach einem Update aus dem Launcher heraus, das ohne Fragen abläuft
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: IsUpdate

[Code]
const
  InstanceName = 'GameLauncher.SingleInstance';
  EventModifyState = 2;
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  RunValue = 'GameLauncher';

function OpenEvent(Access: LongWord; Inherit: LongBool; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Event: THandle): LongBool;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): LongBool;
  external 'CloseHandle@kernel32.dll stdcall';

{ Bittet einen laufenden Launcher, sich zu beenden. Dabei speichert er die laufende Spielsitzung. }
function CloseLauncher: Boolean;
var
  Event: THandle;
  Attempt: Integer;
begin
  Event := OpenEvent(EventModifyState, False, InstanceName + '.Quit');
  if Event <> 0 then
  begin
    SetEvent(Event);
    CloseHandle(Event);
    for Attempt := 1 to 50 do
    begin
      if not CheckForMutexes(InstanceName) then
        Break;
      Sleep(200);
    end;
    { Der Mutex verschwindet kurz vor dem Prozess, der die Dateien noch festhält. }
    Sleep(700);
  end;
  Result := not CheckForMutexes(InstanceName);
end;

function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:Update|0}') = '1';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CloseLauncher then
    Result := 'Der Game Launcher läuft noch. Bitte beende ihn mit einem Rechtsklick auf sein Symbol unten rechts im Infobereich und versuche es erneut.';
end;

function InitializeUninstall: Boolean;
begin
  Result := CloseLauncher;
  if not Result then
    SuppressibleMsgBox('Der Game Launcher läuft noch. Bitte beende ihn mit einem Rechtsklick auf sein Symbol unten rechts im Infobereich und starte die Deinstallation erneut.',
      mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, Data: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  { Den Autostart nur entfernen, wenn er zu dieser Installation gehört. }
  if RegQueryStringValue(HKCU, RunKey, RunValue, Command)
    and (Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Command)) > 0) then
    RegDeleteValue(HKCU, RunKey, RunValue);

  Data := ExpandConstant('{localappdata}\GameLauncher');
  if DirExists(Data) and (SuppressibleMsgBox(
    'Sollen auch deine Daten gelöscht werden?' + #13#10#13#10
    + 'Dazu gehören Favoriten, erfasste Spielzeit, eigene Spiele, Cover und Einstellungen. Deine Spiele selbst bleiben in jedem Fall installiert.',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES) then
    DelTree(Data, True, True, True);
end;
