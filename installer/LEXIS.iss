; Installer of LEXIS, for the current user (no administrator rights), with its licence page.
;   iscc /DVersion=<x.y.z> /DExe=<built exe> /DLicence=<licence file> /DOut=<folder> installer\LEXIS.iss
; docs\build-editions.ps1 runs it after building the exe. LEXIS-LE, a separate edition until 2.0.1, had AppId
; 864ECB34-3C38-40A8-8028-01184B1C6F55: to Windows it is another app, uninstalled on its own.
#define Name "LEXIS"
#define Id "{{2900C2A8-DEF3-424A-BB55-57A99D3617C9}"

[Setup]
AppId={#Id}
AppName={#Name}
AppVersion={#Version}
AppVerName={#Name} {#Version}
AppPublisher=gk-forensics
DefaultDirName={autopf}\{#Name}
DefaultGroupName={#Name}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
LicenseFile={#Licence}
OutputDir={#Out}
OutputBaseFilename={#Name}-{#Version}-win-x64-setup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; The exe is already compressed inside.
Compression=zip
UninstallDisplayIcon={app}\{#Name}.exe
WizardStyle=modern
; .lexiscase opens with LEXIS (the case file written beside each case archive): Explorer is told of the change
ChangesAssociations=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Exe}"; DestDir: "{app}"; DestName: "{#Name}.exe"
Source: "{#Licence}"; DestDir: "{app}"

[Registry]
; per user (HKA = HKCU here, no administrator rights): double-clicking a LEXIS case opens it; removed with LEXIS
Root: HKA; Subkey: "Software\Classes\.lexiscase"; ValueType: string; ValueName: ""; ValueData: "LEXIS.Case"; Flags: uninsdeletevalue
Root: HKA; Subkey: "Software\Classes\LEXIS.Case"; ValueType: string; ValueName: ""; ValueData: "LEXIS case"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\LEXIS.Case\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: "{app}\{#Name}.exe,0"
Root: HKA; Subkey: "Software\Classes\LEXIS.Case\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#Name}.exe"" ""%1"""

[Icons]
Name: "{autoprograms}\{#Name}"; Filename: "{app}\{#Name}.exe"
Name: "{autodesktop}\{#Name}"; Filename: "{app}\{#Name}.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Name}.exe"; Description: "{cm:LaunchProgram,{#Name}}"; Flags: nowait postinstall skipifsilent unchecked
