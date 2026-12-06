[Setup]
AppId={{8E9A4B21-7C3D-4F1A-9B2E-1D5C8A9F0E3B}
AppName=NLauncher
AppVersion=1.0.0
AppPublisher=NLauncher
DefaultDirName={localappdata}\Programs\NLauncher
DefaultGroupName=NLauncher
PrivilegesRequired=lowest
OutputDir=..\release
OutputBaseFilename=NLauncherSetup
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\NLauncher.exe

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\NLauncher"; Filename: "{app}\NLauncher.exe"
Name: "{group}\Удалить NLauncher"; Filename: "{uninstallexe}"
Name: "{autodesktop}\NLauncher"; Filename: "{app}\NLauncher.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NLauncher.exe"; Description: "{cm:LaunchProgram,NLauncher}"; Flags: nowait postinstall skipifsilent
