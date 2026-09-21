#ifndef ReleaseVersion
  #define ReleaseVersion "1.0.0-rc1"
#endif
#ifndef PublishDir
  #define PublishDir SourcePath + "..\artifacts\release\" + ReleaseVersion + "\publish"
#endif
#ifndef ArtifactDir
  #define ArtifactDir SourcePath + "..\artifacts\release\" + ReleaseVersion
#endif
#ifndef ReleaseFileVersion
  #define ReleaseFileVersion "1.0.0.0"
#endif

[Setup]
AppId={{C806A124-4D5C-4D9B-947C-7B95ED2E4E01}
AppName=DisplayCore
AppVersion={#ReleaseVersion}
AppVerName=DisplayCore {#ReleaseVersion}
DefaultDirName={autopf}\DisplayCore
DefaultGroupName=DisplayCore
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
OutputDir={#ArtifactDir}
OutputBaseFilename=DisplayCore Setup
SetupIconFile={#PublishDir}\Assets\Icon\displaycore.ico
UninstallDisplayIcon={app}\DisplayCore.exe
VersionInfoVersion={#ReleaseFileVersion}
VersionInfoProductName=DisplayCore
VersionInfoProductVersion={#ReleaseFileVersion}
VersionInfoProductTextVersion={#ReleaseVersion}
VersionInfoDescription=DisplayCore installer
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UninstallDisplayName=DisplayCore

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\DisplayCore"; Filename: "{app}\DisplayCore.exe"; WorkingDir: "{app}"; IconFilename: "{app}\DisplayCore.exe"
Name: "{autodesktop}\DisplayCore"; Filename: "{app}\DisplayCore.exe"; WorkingDir: "{app}"; IconFilename: "{app}\DisplayCore.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DisplayCore.exe"; Description: "Launch DisplayCore"; Flags: nowait postinstall skipifsilent runasoriginaluser unchecked

[Code]
// Startup remains application-managed. Only remove entries targeting THIS installation;
// never remove another portable/development installation's startup command.
procedure RemoveMatchingStartup(Root: Integer; Key: String);
var
  Command, Target: String;
begin
  if RegQueryStringValue(Root, Key, 'DisplayCore', Command) then begin
    Target := '"' + ExpandConstant('{app}\DisplayCore.exe') + '"';
    if (CompareText(Command, Target) = 0) or
       (CompareText(Command, Target + ' --startup') = 0) or
       (CompareText(Command, Target + ' --background') = 0) then
      RegDeleteValue(Root, Key, 'DisplayCore');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Users: TArrayOfString;
  Index: Integer;
begin
  if CurUninstallStep = usUninstall then begin
    RemoveMatchingStartup(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run');
    if RegGetSubkeyNames(HKU, '', Users) then
      for Index := 0 to GetArrayLength(Users) - 1 do
        RemoveMatchingStartup(HKU, Users[Index] + '\Software\Microsoft\Windows\CurrentVersion\Run');
  end;
  // No AppData deletion: profiles, settings, library metadata and original images survive.
end;
