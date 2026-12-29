; Aufruf: iscc /DVersion=1.0.0 /DSource=<Programmordner> /O<Ausgabe> kadr.iss

[Setup]
AppId={{2B1D5A7E-9C34-4F0A-8E61-3D7A5C94B1E8}
AppName=Kadr
AppVersion={#Version}
AppPublisher=McQuartz
AppPublisherURL=https://github.com/McQuartz/vid-f
DefaultDirName={autopf}\Kadr
DefaultGroupName=Kadr
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=kadr-{#Version}-setup
SetupIconFile=..\src\VidF.App\Assets\kadr.ico
UninstallDisplayIcon={app}\Kadr.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesAssociations=yes
CloseApplications=yes

[Languages]
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"

[InstallDelete]
Type: filesandordirs; Name: "{app}\ffmpeg"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Kadr"; Filename: "{app}\Kadr.exe"
Name: "{autodesktop}\Kadr"; Filename: "{app}\Kadr.exe"; Tasks: desktopicon

[Registry]
; Nur der Eintrag unter "Öffnen mit". Die Standard-App für Videos bleibt, wie sie ist.
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Kadr"
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\shell\open\command"; ValueType: string; ValueData: """{app}\Kadr.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mp4"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mov"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mkv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".avi"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".webm"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".wmv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".flv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".m4v"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mpg"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mpeg"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".ts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".m2ts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".vob"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".ogv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".3gp"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".mxf"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\Kadr.exe\SupportedTypes"; ValueType: string; ValueName: ".gif"; ValueData: ""

[Run]
Filename: "{app}\Kadr.exe"; Description: "{cm:LaunchProgram,Kadr}"; Flags: nowait postinstall skipifsilent

[Code]
{ Bis 1.0.1 hieß das Programm vid-f. Die alte Version geht vorher runter, Einstellungen bleiben erhalten. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Command: String;
  Code, I: Integer;
begin
  if CurStep <> ssInstall then Exit;
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{7C0F6C0E-52B4-4E7B-9B0B-6E0E7E0B9F31}_is1', 'UninstallString', Command) then Exit;
  Command := RemoveQuotes(Command);
  if not Exec(Command, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code) then Exit;
  for I := 1 to 50 do
    if FileExists(Command) then Sleep(200);
end;
