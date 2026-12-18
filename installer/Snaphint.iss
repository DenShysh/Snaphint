; Snaphint installer (Inno Setup 6). Build: ISCC.exe installer\Snaphint.iss
; Per-user install into %LOCALAPPDATA%\Programs\Snaphint, no admin rights needed,
; so the Screenshots folder next to Snaphint.exe stays writable.

#define AppName "Snaphint"
; Version comes from Snaphint.exe (set in src\Snaphint\Snaphint.csproj), so the two never disagree.
#define AppVersion GetStringFileInfo("..\publish\Snaphint.exe", "ProductVersion")
#define AppExe "Snaphint.exe"

[Setup]
AppId={{51324391-A990-4A71-9CA2-F52CBBED9777}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=Snaphint
AppVerName={#AppName} {#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
; Until 1.7.001 the app was BugShot (same AppId, so this is an upgrade): install into the new folder, not the old one.
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=Snaphint-Setup-{#AppVersion}
SetupIconFile=..\src\Snaphint\Assets\Snaphint.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes
; Close a running Snaphint (or a BugShot from before the rename) before install/uninstall (same mutexes as the app).
AppMutex=Snaphint.SingleInstance,BugShot.SingleInstance
CloseApplications=yes

[Languages]
Name: "ukrainian"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ukrainian.DesktopIcon=Створити ярлик на робочому столі
english.DesktopIcon=Create a desktop shortcut
ukrainian.Autostart=Запускати з Windows
english.Autostart=Start with Windows
ukrainian.RunNow=Запустити Snaphint
english.RunNow=Launch Snaphint
ukrainian.NoRuntime=Для роботи Snaphint потрібен .NET Framework 4.8. Він входить до Windows 10 (з версії 1903) і Windows 11, але на цьому комп'ютері його не знайдено.%n%nЗавантажте його з https://dotnet.microsoft.com/download/dotnet-framework/net48%n%nПродовжити встановлення?
english.NoRuntime=Snaphint needs .NET Framework 4.8. It is part of Windows 10 (version 1903 and later) and Windows 11, but it was not found on this computer.%n%nDownload it from https://dotnet.microsoft.com/download/dotnet-framework/net48%n%nContinue the installation?
ukrainian.DeleteData=Видалити також усі знімки і налаштування Snaphint?%n%n%1%n%nЗнімки буде видалено назавжди, без Кошика. Якщо хочете їх зберегти, натисніть «Ні».
english.DeleteData=Also delete all screenshots and Snaphint settings?%n%n%1%n%nThe screenshots will be deleted permanently, not moved to the Recycle Bin. To keep them, choose No.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "autostart"; Description: "{cm:Autostart}"

[Files]
; Only the program. Screenshots are never part of the package, so uninstall leaves them in place.
Source: "..\publish\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Leftovers of BugShot (the old name). Its screenshots stay; Snaphint moves them on its first start.
Type: files; Name: "{localappdata}\Programs\BugShot\BugShot.exe"
Type: files; Name: "{localappdata}\Programs\BugShot\unins000.exe"
Type: files; Name: "{localappdata}\Programs\BugShot\unins000.dat"
Type: files; Name: "{userprograms}\BugShot.lnk"
Type: files; Name: "{userdesktop}\BugShot.lnk"
Type: dirifempty; Name: "{localappdata}\Programs\BugShot"

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
; Same value the app's tray item «Запускати з Windows» uses; removed on uninstall.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Snaphint"; \
    ValueData: """{app}\{#AppExe}"""; Tasks: autostart; Flags: uninsdeletevalue
; BugShot's autostart value (the old name).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "BugShot"; Flags: deletevalue

[UninstallRun]
; Also drop the autostart value if the user enabled it later from the tray.
Filename: "{cmd}"; Parameters: "/C reg delete HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v Snaphint /f"; \
    Flags: runhidden; RunOnceId: "RemoveAutostart"

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:RunNow}"; Flags: postinstall nowait skipifsilent

[Code]
function HasNetFramework48: Boolean;
var
  Release: Cardinal;
begin
  // .NET Framework 4.8 = release 528040 or higher (always true on supported Windows 10/11).
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
            and (Release >= 528040);
end;
function InitializeSetup: Boolean;
begin
  Result := True;
  if not HasNetFramework48 then
    Result := MsgBox(CustomMessage('NoRuntime'), mbConfirmation, MB_YESNO) = IDYES;
end;

// True if the folder exists and holds at least one file or subfolder.
function FolderHasContent(const Dir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(AddBackslash(Dir) + '*', FindRec) then
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
      begin
        Result := True;
        Break;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

// Uninstall: optionally remove the user's screenshots and settings too (default answer: No).
// Asked only when there are screenshots, and never during a silent uninstall.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Shots: String;
begin
  Shots := ExpandConstant('{app}\Screenshots');
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent and FolderHasContent(Shots) then
  begin
    if MsgBox(FmtMessage(CustomMessage('DeleteData'), [Shots]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    begin
      DelTree(ExpandConstant('{app}\Screenshots'), True, True, True);
      DelTree(ExpandConstant('{userappdata}\Snaphint'), True, True, True);
      RemoveDir(ExpandConstant('{app}'));
    end;
  end;
end;
