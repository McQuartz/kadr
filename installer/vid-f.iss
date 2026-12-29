; Aufruf: iscc /DVersion=1.0.0 /DSource=<Programmordner> /O<Ausgabe> vid-f.iss

[Setup]
AppId={{7C0F6C0E-52B4-4E7B-9B0B-6E0E7E0B9F31}
AppName=vid-f
AppVersion={#Version}
AppPublisher=McQuartz
AppPublisherURL=https://github.com/McQuartz/vid-f
DefaultDirName={autopf}\vid-f
DefaultGroupName=vid-f
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputBaseFilename=vid-f-{#Version}-setup
SetupIconFile=..\src\VidF.App\Assets\vid-f.ico
UninstallDisplayIcon={app}\vid-f.exe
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
Name: "{autoprograms}\vid-f"; Filename: "{app}\vid-f.exe"
Name: "{autodesktop}\vid-f"; Filename: "{app}\vid-f.exe"; Tasks: desktopicon

[Registry]
; Nur der Eintrag unter "Öffnen mit". Die Standard-App für Videos bleibt, wie sie ist.
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "vid-f"
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\shell\open\command"; ValueType: string; ValueData: """{app}\vid-f.exe"" ""%1"""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mp4"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mov"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mkv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".avi"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".webm"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".wmv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".flv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".m4v"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mpg"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mpeg"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".ts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".m2ts"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".vob"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".ogv"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".3gp"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".mxf"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\Applications\vid-f.exe\SupportedTypes"; ValueType: string; ValueName: ".gif"; ValueData: ""

[Run]
Filename: "{app}\vid-f.exe"; Description: "{cm:LaunchProgram,vid-f}"; Flags: nowait postinstall skipifsilent
