; Inno Setup 6 script for Soundscape Tool. Built by build/publish.ps1, which passes AppVersion, PublishDir, OutputDir.
; Installs per user (no administrator rights). Registers only its own .ssp (SoundScapeProgress) files; never .txt.

#ifndef AppVersion
  #define AppVersion "1.1.3"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish-win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\artifacts"
#endif

[Setup]
AppId={{6C3B4E0A-8E43-4F0F-9A57-3C2F1D7B5E21}
AppName=Soundscape Tool
AppVersion={#AppVersion}
AppPublisher=Soundscape Tool contributors
DefaultDirName={localappdata}\Programs\SoundscapeTool
DefaultGroupName=Soundscape Tool
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
OutputDir={#OutputDir}
OutputBaseFilename=SoundscapeTool-{#AppVersion}-setup
LicenseFile=..\LICENSE
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\SoundscapeTool.exe
SetupIconFile=..\src\SoundscapeTool.App\Assets\SoundScapeEditor-logo.ico
WizardStyle=modern
ChangesAssociations=yes

[Registry]
Root: HKA; Subkey: "Software\Classes\.ssp"; ValueType: string; ValueName: ""; ValueData: "SoundscapeTool.Progress"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Classes\SoundscapeTool.Progress"; ValueType: string; ValueName: ""; ValueData: "SoundScapeProgress"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\SoundscapeTool.Progress\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\SoundscapeTool.exe"",0"
Root: HKA; Subkey: "Software\Classes\SoundscapeTool.Progress\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\SoundscapeTool.exe"" ""%1"""

[Files]
Source: "{#PublishDir}\SoundscapeTool.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\LICENSE"; DestDir: "{app}"
Source: "{#PublishDir}\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"
Source: "{#PublishDir}\README.md"; DestDir: "{app}"

[Icons]
Name: "{group}\Soundscape Tool"; Filename: "{app}\SoundscapeTool.exe"
Name: "{userdesktop}\Soundscape Tool"; Filename: "{app}\SoundscapeTool.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked

[Run]
Filename: "{app}\SoundscapeTool.exe"; Description: "Start Soundscape Tool"; Flags: nowait postinstall skipifsilent
