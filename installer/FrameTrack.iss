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
Filename: "{tmp}\PawnIO_setup.exe"; Parameters: "-install -silent"; StatusMsg: "Installing the PawnIO driver..."; Tasks: pawnio; Flags: waituntilterminated
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=1"; StatusMsg: "Setting up start with Windows..."; Tasks: startup; Flags: runhidden waituntilterminated
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=0"; Tasks: not startup; Flags: runhidden waituntilterminated
Filename: "{app}\FrameTrack.exe"; Description: "Launch FrameTrack"; Flags: postinstall nowait skipifsilent runascurrentuser
; In-app updates run the installer with /RESTARTAPP: start the new version when done.
Filename: "{app}\FrameTrack.exe"; Flags: nowait runascurrentuser; Check: RestartAfterUpdate

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM FrameTrack.exe"; Flags: runhidden waituntilterminated; RunOnceId: "StopFrameTrack"
Filename: "{app}\FrameTrack.exe"; Parameters: "--set-startup=0"; Flags: runhidden waituntilterminated; RunOnceId: "RemoveStartupTask"

[Code]
var
  DownloadPage: TDownloadWizardPage;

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
  if WizardIsTaskSelected('pawnio') then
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

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  // Stop a running copy so its files can be replaced on upgrade.
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM FrameTrack.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Result := '';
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

function RestartAfterUpdate: Boolean;
begin
  Result := Pos('/RESTARTAPP', Uppercase(GetCmdTail)) > 0;
end;
