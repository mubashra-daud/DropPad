; DropPad for Windows — Inno Setup Installer Script
; Compile via: ISCC.exe /DSourceDir="..\publish\win-x64" /DOutputDir="..\publish\dist" DropPad.iss

#ifndef SourceDir
  #define SourceDir "..\publish\win-x64"
#endif
#ifndef OutputDir
  #define OutputDir "..\publish\dist"
#endif

[Setup]
AppId={{8D6B2A1E-9C4F-4E7A-9B3C-2F7A4D5E1109}
AppName=DropPad
AppVersion=1.0.0
AppPublisher=DropPad
DefaultDirName={localappdata}\Programs\DropPad
DefaultGroupName=DropPad
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
SetupIconFile=..\src\DropShelf.App\Assets\DropPad.ico
UninstallDisplayIcon={app}\DropPad.exe
OutputDir={#OutputDir}
OutputBaseFilename=DropPad-Setup-1.0.0-win-x64
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "autostart"; Description: "Launch DropPad at Windows login (minimized to system tray)"; GroupDescription: "Startup:"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\DropPad"; Filename: "{app}\DropPad.exe"
Name: "{autodesktop}\DropPad"; Filename: "{app}\DropPad.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "DropPad"; ValueData: """{app}\DropPad.exe"" --minimized"; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\DropPad.exe"; Description: "{cm:LaunchProgram,DropPad}"; Flags: nowait postinstall skipifsilent
