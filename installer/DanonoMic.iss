; Danono Mic installer (Inno Setup 6). Built by ..\build.ps1, which passes AppVersion and DistDir.
; Installs for the current user only, so neither installing nor updating needs administrator rights.

; The names below can be overridden on the command line, so the install/uninstall flow can be
; tried out as a separate "test" product without touching a real installation.
#ifndef AppName
  #define AppName "Danono Mic"
  #define AppGuid "5B7E0C2A-9D41-4C7E-8F0B-3A6D2E91C4F8"
  #define DataName "DanonoMic"      ; %APPDATA%\... and the start-with-Windows entry
  #define OldName "PD200XControl"   ; settings folder of the previous version
  #define OldDirName "PD200X控制台"  ; program folder of the previous version
#endif
#define AppExe "DanonoMic.exe"
; Windows caches a shortcut's picture by file name. Shortcuts point at an icon file whose name changes
; only when the picture does, so an update shows the new icon at once and an unchanged one stays put.
#define IconFile "icon-" + Copy(GetSHA1OfFile(SourcePath + "..\src\app.ico"), 1, 8) + ".ico"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#ifndef AppVersion
  #error Run build.ps1 instead of compiling this file directly
#endif

[Setup]
AppId={{{#AppGuid}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Danono Studio
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={code:DefaultDir}
; An update goes straight over the installed copy, wherever it is
UsePreviousAppDir=yes
DisableDirPage=auto
DisableProgramGroupPage=yes
DisableWelcomePage=no
OutputDir=..\dist
OutputBaseFilename=Danono_Mic_Setup_{#AppVersion}
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#IconFile}
; tells Explorer to re-read icons when setup finishes
ChangesAssociations=yes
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
zh.ConfirmUninstall=確定要解除安裝 %1 嗎？%n%n下一步可以選擇要不要保留你的設定。

[CustomMessages]
zh.DesktopIcon=建立桌面捷徑
zh.AutoStart=開機時自動啟動（縮在系統匣）
zh.Options=選項：
zh.LaunchApp=啟動 {#AppName}
zh.Uninstall=解除安裝 {#AppName}
zh.Found=已找到安裝在這裡的版本：%n%1%n%n按「下一步」會直接覆蓋更新，你的設定會保留。
zh.KeepTitle=解除安裝 %1
zh.KeepBox=保留我的設定（設定檔、自訂音色、快捷鍵）
zh.KeepHint=勾選：之後重新安裝可以接著用。%n不勾選：設定、備份和錯誤紀錄全部刪除，無法復原。
zh.Remove=解除安裝
zh.Cancel=取消
en.Found=An installed copy was found here:%n%1%n%nClick Next to update it in place. Your settings are kept.
en.KeepTitle=Uninstall %1
en.KeepBox=Keep my settings (profiles, custom tones, hotkeys)
en.KeepHint=Checked: a later install picks them up again.%nUnchecked: settings, backups and logs are deleted for good.
en.Remove=Uninstall
en.Cancel=Cancel
zh.OldRunning=舊版「PD200X 控制台」還在執行。%n%n請先在右下角系統匣的圖示按右鍵 →「結束」，再安裝一次。
zh.StillRunning=無法結束正在執行的 Danono Mic，請先從系統匣結束它。
en.DesktopIcon=Create a desktop shortcut
en.AutoStart=Start with Windows (in the tray)
en.Options=Options:
en.LaunchApp=Start {#AppName}
en.Uninstall=Uninstall {#AppName}
en.OldRunning=The previous version is still running. Exit it from the tray icon, then install again.
en.StillRunning=Danono Mic could not be closed. Exit it from the tray icon first.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:Options}"
Name: "autostart"; Description: "{cm:AutoStart}"; GroupDescription: "{cm:Options}"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{app}\icon-*.ico"
Type: files; Name: "{userappdata}\{#DataName}\taskbar-icon-*.ico"
; the program under its previous name
Type: files; Name: "{localappdata}\Programs\{#OldDirName}\{#OldDirName}.exe"
Type: files; Name: "{userprograms}\PD200X 控制台.lnk"

[Files]
Source: "{#DistDir}\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion
Source: "..\src\app.ico"; DestDir: "{app}"; DestName: "{#IconFile}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#IconFile}"
; The uninstaller itself is called unins000.exe, which nobody recognizes
Name: "{app}\{cm:Uninstall}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\{#IconFile}"; Tasks: desktopicon

[Registry]
; Not on silent updates, so that turning it off inside the program stays off
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#DataName}"; ValueData: """{app}\{#AppExe}"" --tray"; Tasks: autostart; Check: not WizardSilent
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "{#DataName}"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
; after a built-in update
Filename: "{app}\{#AppExe}"; Flags: nowait; Check: Relaunch

[UninstallRun]
Filename: "{app}\{#AppExe}"; Parameters: "--quit"; Flags: waituntilterminated; RunOnceId: "Quit"

[UninstallDelete]
; things the program or Windows made after installing; none of them are the user's settings
Type: filesandordirs; Name: "{%TEMP}\{#DataName}Update"
Type: filesandordirs; Name: "{%TEMP}\.net\{#DataName}"
Type: files; Name: "{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\{#AppName}.lnk"
Type: files; Name: "{userappdata}\{#DataName}\error.log"
Type: files; Name: "{userappdata}\{#DataName}\taskbar-icon-*.ico"
Type: dirifempty; Name: "{userappdata}\{#DataName}"
Type: dirifempty; Name: "{app}"

[Code]
var
  KeepData: Boolean;

// Where an earlier install lives: the uninstall record, or failing that the start-with-Windows entry.
function InstalledDir: String;
var
  Value: String;
  I: Integer;
begin
  Result := '';
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' + '{' + '{#AppGuid}' + '}_is1',
    'Inno Setup: App Path', Value) and FileExists(AddBackslash(Value) + '{#AppExe}') then
    Result := Value
  else if RegQueryStringValue(HKCU, '{#RunKey}', '{#DataName}', Value) then
  begin
    // "C:\...\DanonoMic.exe" --tray
    if Copy(Value, 1, 1) = '"' then Delete(Value, 1, 1);
    // Compare character by character: with a one-character needle Pos counts ANSI bytes, which is
    // wrong after Chinese in the path. ('.exe' was not affected in Inno Setup 6.7.4.)
    for I := 1 to Length(Value) - 3 do
      if CompareText(Copy(Value, I, 4), '.exe') = 0 then
      begin
        Value := Copy(Value, 1, I + 3);
        if (CompareText(ExtractFileName(Value), '{#AppExe}') = 0) and FileExists(Value) then
          Result := ExtractFileDir(Value);
        Break;
      end;
  end;
end;

function DefaultDir(Param: String): String;
begin
  Result := InstalledDir;
  if Result = '' then Result := ExpandConstant('{autopf}\{#AppName}');
end;

procedure InitializeWizard;
begin
  if InstalledDir <> '' then
    WizardForm.WelcomeLabel2.Caption := FmtMessage(CustomMessage('Found'), [InstalledDir]);
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = wpSelectDir) and (InstalledDir <> '');
end;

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

procedure SHChangeNotify(EventId: Integer; Flags: Cardinal; Item1: String; Item2: Integer);
  external 'SHChangeNotify@shell32.dll stdcall';

// Shortcuts the user made (taskbar pins above all) are edited where they are, never replaced, so a pin
// keeps its place and the running window still groups with it. Remove = uninstalling.
procedure FixShortcuts(Folder: String; Remove: Boolean);
var
  Found: TFindRec;
  Shell, Link: Variant;
  Path, Target, Exe: String;
begin
  Exe := ExpandConstant('{app}\{#AppExe}');
  if not FindFirst(Folder + '\*.lnk', Found) then Exit;
  try
    repeat
      Path := Folder + '\' + Found.Name;
      try
        Shell := CreateOleObject('WScript.Shell');
        Link := Shell.CreateShortcut(Path);
        Target := Link.TargetPath;
        // this program, or the one it used to be called
        if (CompareText(Target, Exe) = 0) or
           (CompareText(Target, ExpandConstant('{localappdata}\Programs\{#OldDirName}\{#OldDirName}.exe')) = 0) then
        begin
          if Remove then
            DeleteFile(Path)
          else
          begin
            Link.TargetPath := Exe;
            Link.WorkingDirectory := ExpandConstant('{app}');
            Link.IconLocation := ExpandConstant('{app}\{#IconFile}') + ',0';
            Link.Save;
            SHChangeNotify($2000, $5, Path, 0);  // this shortcut changed
          end;
        end;
      except
        Log('Could not update shortcut ' + Path + ': ' + GetExceptionMessage);
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

function PinFolder: String;
begin
  Result := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar');
end;

// Start-with-Windows chosen in the previous version carries over
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    FixShortcuts(PinFolder, False);
    FixShortcuts(ExpandConstant('{userdesktop}'), False);
  end;
  if (CurStep = ssPostInstall) and RegValueExists(HKCU, '{#RunKey}', '{#OldName}') then
  begin
    RegWriteStringValue(HKCU, '{#RunKey}', '{#DataName}', '"' + ExpandConstant('{app}\{#AppExe}') + '" --tray');
    RegDeleteValue(HKCU, '{#RunKey}', '{#OldName}');
  end;
end;

// The "keep my settings" question. False = the user backed out.
function AskKeepData: Boolean;
var
  Form: TSetupForm;
  Box: TNewCheckBox;
  Hint: TNewStaticText;
  Ok, Cancel: TNewButton;
begin
  Form := CreateCustomForm(ScaleX(420), ScaleY(150), False, False);
  try
    Form.Caption := FmtMessage(CustomMessage('KeepTitle'), ['{#AppName}']);

    Box := TNewCheckBox.Create(Form);
    Box.Parent := Form;
    Box.SetBounds(ScaleX(20), ScaleY(20), Form.ClientWidth - ScaleX(40), ScaleY(22));
    Box.Caption := CustomMessage('KeepBox');
    Box.Checked := True;

    Hint := TNewStaticText.Create(Form);
    Hint.Parent := Form;
    Hint.SetBounds(ScaleX(38), ScaleY(50), Form.ClientWidth - ScaleX(58), ScaleY(40));
    Hint.AutoSize := False;
    Hint.WordWrap := True;
    Hint.Caption := CustomMessage('KeepHint');

    Cancel := TNewButton.Create(Form);
    Cancel.Parent := Form;
    Cancel.SetBounds(Form.ClientWidth - ScaleX(110), ScaleY(110), ScaleX(90), ScaleY(26));
    Cancel.Caption := CustomMessage('Cancel');
    Cancel.ModalResult := mrCancel;
    Cancel.Cancel := True;

    Ok := TNewButton.Create(Form);
    Ok.Parent := Form;
    Ok.SetBounds(Cancel.Left - ScaleX(100), Cancel.Top, ScaleX(90), ScaleY(26));
    Ok.Caption := CustomMessage('Remove');
    Ok.ModalResult := mrOk;
    Ok.Default := True;

    // the window comes out taller than asked on scaled screens, so fit it to its contents
    Form.ClientHeight := Ok.Top + Ok.Height + ScaleY(16);

    Result := Form.ShowModal = mrOk;
    KeepData := Box.Checked;
  finally
    Form.Free;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usAppMutexCheck then
  begin
    // A silent uninstall keeps the settings unless it is told otherwise with /DELETEDATA=1
    KeepData := ExpandConstant('{param:DELETEDATA|0}') <> '1';
    if not UninstallSilent then
      if not AskKeepData then Abort;
  end;
  if CurUninstallStep = usUninstall then FixShortcuts(PinFolder, True);
  if CurUninstallStep = usPostUninstall then
  begin
    RegDeleteValue(HKCU, '{#RunKey}', '{#OldName}');
    if not KeepData then
    begin
      DelTree(ExpandConstant('{userappdata}\{#DataName}'), True, True, True);
      DelTree(ExpandConstant('{userappdata}\{#OldName}'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\Programs\{#OldDirName}'), True, True, True);
    end;
  end;
end;
