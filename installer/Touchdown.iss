#ifndef MyAppVersion
  #define MyAppVersion "0.11.25"
#endif
#ifndef PublishDir
  #define PublishDir "..\out\Touchdown"
#endif

[Setup]
AppId={{7E8B3D24-4A19-4C8F-9B62-2F1A8E50C911}
AppName=Touchdown
AppVersion={#MyAppVersion}
AppPublisher=Touchdown
AppPublisherURL=https://github.com/halilogia/touchdown
AppSupportURL=https://github.com/halilogia/touchdown/issues
AppUpdatesURL=https://github.com/halilogia/touchdown/releases
DefaultDirName={autopf}\Touchdown
PrivilegesRequired=lowest
DisableDirPage=no
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\assets\touchdown.ico
UninstallDisplayIcon={app}\Touchdown.exe
OutputBaseFilename=Touchdown-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
ShowLanguageDialog=auto

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Touchdown"; Filename: "{app}\Touchdown.exe"
Name: "{autodesktop}\Touchdown"; Filename: "{app}\Touchdown.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Touchdown.exe"; Description: "{cm:LaunchProgram,Touchdown}"; Flags: nowait postinstall
