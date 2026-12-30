; Setup wizard, built by scripts/publish.ps1 with Inno Setup 6. For the current user only, no
; administrator rights. Never start the result on a development PC for testing (manual test M08).
#ifndef Version
  #error Build this with scripts/publish.ps1
#endif

[Setup]
AppId={{7C0A3B52-52C1-4C1D-9E53-5D1D0E7C6A41}
AppName=AfterClean
AppVersion={#Version}
AppPublisher=AfterClean
VersionInfoVersion={#Version}
VersionInfoDescription=AfterClean Setup
DefaultDirName={autopf}\AfterClean
PrivilegesRequired=lowest
MinVersion=10.0.22000
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
WizardStyle=modern
SetupIconFile=..\..\src\AfterClean.App\app.ico
UninstallDisplayIcon={app}\AfterClean.App.exe
UninstallDisplayName=AfterClean
; The app's own mutex. Setup and uninstall ask the user to exit the app first.
AppMutex=AfterClean.App
CloseApplications=no
Compression=lzma2
SolidCompression=yes
OutputBaseFilename=AfterClean-Setup
MissingMessagesWarning=yes
NotRecognizedMessagesWarning=yes

[Languages]
Name: "ko"; MessagesFile: "compiler:Languages\Korean.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ko.DeleteData=설정, 최근 결과, 로그도 지울까요?
en.DeleteData=Also delete the settings, recent results and logs?

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
Source: "{#Source}\AfterClean.App.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\*.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\USER_GUIDE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Source}\USER_GUIDE.en.md"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; The language counts only until the app has been set up.
Name: "{autoprograms}\AfterClean"; Filename: "{app}\AfterClean.App.exe"; Parameters: "--language {language}"
Name: "{autodesktop}\AfterClean"; Filename: "{app}\AfterClean.App.exe"; Parameters: "--language {language}"; Tasks: desktopicon

[Run]
Filename: "{app}\AfterClean.App.exe"; Parameters: "--language {language}"; Description: "{cm:LaunchProgram,AfterClean}"; Flags: nowait postinstall skipifsilent

[Code]
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';

{ Automatic start is turned on in the app. Another copy's entry is left alone. }
procedure RemoveStartup;
var
  Command: String;
begin
  if RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'AfterClean', Command)
    and (CompareText(Command, '"' + ExpandConstant('{app}\AfterClean.App.exe') + '"') = 0) then
    RegDeleteValue(HKEY_CURRENT_USER, RunKey, 'AfterClean');
end;

{ Only files that the app writes, by name. }
procedure RemoveData;
var
  Folder: String;
begin
  Folder := ExpandConstant('{localappdata}\AfterClean');
  DeleteFile(Folder + '\settings.json');
  DeleteFile(Folder + '\state.json');
  DeleteFile(Folder + '\settings.json.tmp');
  DeleteFile(Folder + '\state.json.tmp');
  DeleteFile(Folder + '\log.txt');
  DeleteFile(Folder + '\log.1.txt');
  DeleteFile(Folder + '\log.2.txt');
  RemoveDir(Folder);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveStartup;
    if SuppressibleMsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      RemoveData;
  end;
end;
