#ifndef AppVersion
  #define AppVersion "1.1.0"
#endif

[Setup]
AppId={{8B3F2D4E-9A1C-4E6B-B8E1-7C3F9D2A1E44}
AppName=Quota Desk
AppVersion={#AppVersion}
AppVerName=Quota Desk {#AppVersion}
AppPublisher=Quota Desk
AppPublisherURL=https://github.com/makanafendi/quota-desk
AppSupportURL=https://github.com/makanafendi/quota-desk
DefaultDirName={localappdata}\Programs\Quota Desk
DisableDirPage=auto
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=commandline
OutputDir=..\release
OutputBaseFilename=Quota Desk Setup
SetupIconFile=..\build\icon.ico
UninstallDisplayIcon={app}\Quota Desk.exe
UninstallDisplayName=Quota Desk
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=Quota Desk
VersionInfoProductVersion={#AppVersion}.0
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=force
CloseApplicationsFilter=Quota Desk.exe,Usage Checker.exe,Usage-Checker.exe,Codex-Usage.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "Launch Quota Desk automatically when Windows starts"; GroupDescription: "Startup:"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\Usage Checker.exe"
Type: files; Name: "{app}\Usage-Checker.exe"
Type: files; Name: "{app}\Codex-Usage.exe"
Type: files; Name: "{app}\Usage Checker Setup.exe"
Type: files; Name: "{app}\Quota Desk Setup.exe"
Type: files; Name: "{autoprograms}\Usage Checker.lnk"
Type: files; Name: "{autodesktop}\Usage Checker.lnk"

[Files]
Source: "..\release\Quota Desk.exe"; DestDir: "{app}"; Flags: ignoreversion

[UninstallDelete]
Type: files; Name: "{app}\Quota Desk.exe.old*"
Type: files; Name: "{app}\Usage Checker.exe.old*"

[Icons]
Name: "{autoprograms}\Quota Desk"; Filename: "{app}\Quota Desk.exe"; AppUserModelID: "UsageChecker.App"; Comment: "Monitor Codex, Cursor/Grok, Antigravity, and Claude quotas"
Name: "{autodesktop}\Quota Desk"; Filename: "{app}\Quota Desk.exe"; AppUserModelID: "UsageChecker.App"; Comment: "Monitor Codex, Cursor/Grok, Antigravity, and Claude quotas"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Quota Desk"; ValueData: """{app}\Quota Desk.exe"""; Flags: uninsdeletevalue; Tasks: autostart

[Run]
Filename: "{app}\Quota Desk.exe"; Description: "{cm:LaunchProgram,Quota Desk}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\Quota Desk.exe"; Flags: nowait postinstall; Check: ShouldRelaunchAfterSilentUpdate

[Code]
function ShouldRelaunchAfterSilentUpdate: Boolean;
begin
  Result := ExpandConstant('{param:LAUNCHAFTERUPDATE|0}') = '1';
end;

procedure CleanupLegacyInstallerArtifacts;
begin
  RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\UsageChecker');
  RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Usage Checker');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    CleanupLegacyInstallerArtifacts;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Quota Desk');
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Usage Checker');
    if not UninstallSilent then
    begin
      DataDir := ExpandConstant('{userappdata}\codex-usage');
      if DirExists(DataDir) then
      begin
        if MsgBox(
          'Do you also want to remove saved accounts, encrypted tokens, and app settings in:' + #13#10 +
          DataDir + #13#10#13#10 +
          'Choose "No" to keep your saved accounts for future installs.',
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        begin
          DelTree(DataDir, True, True, True);
        end;
      end;
    end;
  end;
end;
