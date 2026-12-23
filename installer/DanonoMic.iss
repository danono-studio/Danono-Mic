; Danono Mic installer (Inno Setup 6). Built by ..\build.ps1, which passes AppVersion and DistDir.
; Installs for the current user only, so neither installing nor updating needs administrator rights.

#define AppName "Danono Mic"
#define AppExe "DanonoMic.exe"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#ifndef AppVersion
  #error Run build.ps1 instead of compiling this file directly
#endif

[Setup]
AppId={{5B7E0C2A-9D41-4C7E-8F0B-3A6D2E91C4F8}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Danono Studio
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableDirPage=auto
DisableProgramGroupPage=yes
DisableWelcomePage=no
OutputDir=..\dist
OutputBaseFilename=Danono_Mic_Setup_{#AppVersion}
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "zh"; MessagesFile: "compiler:Default.isl,ChineseTraditional.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
zh.ConfirmUninstall=確定要解除安裝 %1 嗎？%n%n你的設定會保留，之後重新安裝還能用。

[CustomMessages]
zh.DesktopIcon=建立桌面捷徑
zh.AutoStart=開機時自動啟動（縮在系統匣）
zh.Options=選項：
zh.LaunchApp=啟動 Danono Mic
zh.Uninstall=解除安裝 Danono Mic
zh.OldRunning=舊版「PD200X 控制台」還在執行。%n%n請先在右下角系統匣的圖示按右鍵 →「結束」，再安裝一次。
zh.StillRunning=無法結束正在執行的 Danono Mic，請先從系統匣結束它。
en.DesktopIcon=Create a desktop shortcut
en.AutoStart=Start with Windows (in the tray)
en.Options=Options:
en.LaunchApp=Start Danono Mic
en.Uninstall=Uninstall Danono Mic
en.OldRunning=The previous version is still running. Exit it from the tray icon, then install again.
en.StillRunning=Danono Mic could not be closed. Exit it from the tray icon first.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Options}"
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:Options}"; Flags: unchecked

[InstallDelete]
; the program under its previous name
Type: files; Name: "{localappdata}\Programs\PD200X控制台\PD200X控制台.exe"
Type: files; Name: "{userprograms}\PD200X 控制台.lnk"

[Files]
Source: "{#DistDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
; The uninstaller itself is called unins000.exe, which nobody recognizes
Name: "{app}\{cm:Uninstall}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Not on silent updates, so that turning it off inside the program stays off
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "DanonoMic"; ValueData: """{app}\{#AppExe}"" --tray"; Tasks: autostart; Check: not WizardSilent
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "DanonoMic"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
; after a built-in update
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: Relaunch

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--quit"; Flags: waituntilterminated; RunOnceId: "Quit"

[UninstallDelete]
Type: dirifempty; Name: "{app}"

[Code]
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  if CheckForMutexes('PD200XControl.v2') then
    Result := CustomMessage('OldRunning')
  else if FileExists(ExpandConstant('{app}\{#AppExe}')) then
    if not Exec(ExpandConstant('{app}\{#AppExe}'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
      Result := CustomMessage('StillRunning');
end;

function Relaunch: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

// Start-with-Windows chosen in the previous version carries over
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and RegValueExists(HKCU, '{#RunKey}', 'PD200XControl') then
  begin
    RegWriteStringValue(HKCU, '{#RunKey}', 'DanonoMic', '"' + ExpandConstant('{app}\{#AppExe}') + '" --tray');
    RegDeleteValue(HKCU, '{#RunKey}', 'PD200XControl');
  end;
end;
