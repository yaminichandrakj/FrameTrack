; FrameTrack installer (Inno Setup 6). Built by GitHub Actions:
;   ISCC /DAppVersion=0.2.0 /DSourceDir=<publish folder> installer\FrameTrack.iss

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\out"
#endif

[Setup]
AppId={{7E3C1B52-4F7A-4C1E-9B6D-2F8A5D0C9E41}
AppName=FrameTrack
AppVersion={#AppVersion}
AppVerName=FrameTrack {#AppVersion}
AppPublisher=FrameTrack contributors
AppPublisherURL=https://github.com/yaminichandrakj/FrameTrack
AppSupportURL=https://github.com/yaminichandrakj/FrameTrack/issues
AppUpdatesURL=https://github.com/yaminichandrakj/FrameTrack/releases
DefaultDirName={autopf}\FrameTrack
DefaultGroupName=FrameTrack
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=FrameTrack-Setup-{#AppVersion}
SetupIconFile=..\FrameTrack\FrameTrack.ico
UninstallDisplayIcon={app}\FrameTrack.exe
UninstallDisplayName=FrameTrack
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=force
VersionInfoVersion={#AppVersion}
VersionInfoProductName=FrameTrack

[Tasks]
Name: "startup"; Description: "Start FrameTrack when I sign in to Windows"; GroupDescription: "Startup:"
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked
Name: "pawnio"; Description: "Install the PawnIO driver (needed for CPU temperatures; downloaded from its official release)"; GroupDescription: "Drivers:"; Check: not PawnIOInstalled

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\FrameTrack"; Filename: "{app}\FrameTrack.exe"
Name: "{autodesktop}\FrameTrack"; Filename: "{app}\FrameTrack.exe"; Tasks: desktopicon

[Run]
Filename: "{tmp}\dotnet-desktop-runtime.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Installing the .NET 8 Desktop Runtime..."; Check: NeedsDotNet; Flags: waituntilterminated
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "Installing the PawnIO driver..."; Tasks: pawnio; Check: not IsAppUpdate; Flags: waituntilterminated
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=1"; StatusMsg: "Setting up start with Windows..."; Tasks: startup; Check: not IsAppUpdate; Flags: runhidden waituntilterminated
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=0"; Tasks: not startup; Check: not IsAppUpdate; Flags: runhidden waituntilterminated
Filename: "{app}\FrameTrack.exe"; Description: "Launch FrameTrack"; Flags: postinstall nowait skipifsilent runascurrentuser
; In-app updates run the installer with /RESTARTAPP: start the new version when done, and leave
; "Start with Windows" alone, since it may have been changed in FrameTrack's settings since the first install.
Filename: "{app}\FrameTrack.exe"; Flags: nowait runascurrentuser; Check: IsAppUpdate

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM FrameTrack.exe"; Flags: runhidden waituntilterminated; RunOnceId: "StopFrameTrack"
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=0"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveStartupTask"

[Code]
var
  DownloadPage: TDownloadWizardPage;
  Installed: Boolean;

function OpenEvent(Access: LongWord; Inherit: LongBool; Name: String): LongWord;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: LongWord): LongBool;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: LongWord): LongBool;
  external 'CloseHandle@kernel32.dll stdcall';

function IsAppUpdate: Boolean;
begin
  Result := Pos('/RESTARTAPP', Uppercase(GetCmdTail)) > 0;
end;

function NeedsDotNet: Boolean;
var
  FindRec: TFindRec;
begin
  Result := True;
  if FindFirst(ExpandConstant('{commonpf64}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  begin
    Result := False;
    FindClose(FindRec);
  end;
end;

function PawnIOInstalled: Boolean;
begin
  Result := RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO')
    or FileExists(ExpandConstant('{commonpf64}\PawnIO\uninstall.exe'));
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Count: Integer;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;

  DownloadPage.Clear;
  Count := 0;
  if NeedsDotNet then
  begin
    DownloadPage.Add('https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe', 'dotnet-desktop-runtime.exe', '');
    Count := Count + 1;
  end;
  // An app update must not fail because an optional driver couldn't be downloaded.
  if WizardIsTaskSelected('pawnio') and not IsAppUpdate then
  begin
    DownloadPage.Add('https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe', 'PawnIO_setup.exe', '');
    Count := Count + 1;
  end;
  if Count = 0 then Exit;

  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if not DownloadPage.AbortedByUser then
        SuppressibleMsgBox(AddPeriod(GetExceptionMessage), mbCriticalError, MB_OK, IDOK);
      Result := False;
    end;
  finally
    DownloadPage.Hide;
  end;
end;

// True once nothing holds the file open (or it isn't there), so it can be replaced.
function FileIsFree(const Path: String): Boolean;
var
  F: TFileStream;
begin
  Result := True;
  if not FileExists(Path) then Exit;
  try
    F := TFileStream.Create(Path, fmOpenReadWrite or fmShareExclusive);
    F.Free;
  except
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code, I: Integer;
  Event: LongWord;
begin
  Result := '';
  // Ask a running copy to close properly (EVENT_MODIFY_STATE = 2), then wait for it.
  Event := OpenEvent(2, False, 'FrameTrack.Quit');
  if Event <> 0 then
  begin
    Log('Asking FrameTrack to close');
    SetEvent(Event);
    CloseHandle(Event);
  end;
  if (Event <> 0) or IsAppUpdate then
    for I := 1 to 40 do
    begin
      if not CheckForMutexes('FrameTrack.SingleInstance') then Break;
      Sleep(250);
    end;
  // Whatever is still running (or too old to be asked) is stopped.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM FrameTrack.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);

  // Windows lets go of the files a moment after the programs end; PresentMon closes along with FrameTrack.
  for I := 1 to 60 do
  begin
    if FileIsFree(ExpandConstant('{app}\FrameTrack.exe')) and FileIsFree(ExpandConstant('{app}\PresentMon.exe')) then Exit;
    Sleep(250);
  end;
  Result := 'FrameTrack''s files are still in use by another program. Close it, or restart Windows, and try again.';
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then Installed := True;
end;

// If an app update failed after FrameTrack was closed, start the version that is still installed.
procedure DeinitializeSetup;
var
  Exe: String;
  Code: Integer;
begin
  if Installed or not IsAppUpdate then Exit;
  if CheckForMutexes('FrameTrack.SingleInstance') then Exit;
  try
    Exe := ExpandConstant('{app}\FrameTrack.exe');
    Log('Update failed; starting the installed version again');
    if FileExists(Exe) then Exec(Exe, '', ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, Code);
  except
    Log('Could not restart FrameTrack: ' + GetExceptionMessage);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  SettingsDir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  SettingsDir := ExpandConstant('{userappdata}\FrameTrack');
  if DirExists(SettingsDir) and not UninstallSilent then
    if MsgBox('Also delete your FrameTrack settings?', mbConfirmation, MB_YESNO) = IDYES then
      DelTree(SettingsDir, True, True, True);
end;
