; FileCat per-machine installer (plan §19.3, ADR-15), for x64 or ARM64 Windows (D-48).
; Build: run eng/publish.ps1 first (with -Runtime win-arm64 for ARM64), then eng/Compile-WindowsInstaller.ps1, which
; checks the payload against its setup SBOM and passes PayloadDir, TextDir and the output folder; by hand:
;   iscc /DAppVersion=0.1.0 eng\installer\FileCat.iss               (x64)
;   iscc /DAppVersion=0.1.0 /DArch=arm64 eng\installer\FileCat.iss  (ARM64)
; The pinned Inno Setup tool builds the shipped installer engine/loader/uninstaller (modified BSD license).
; Binaries go to Program Files (administrator-protected), which later elevated and sandboxed helpers require.

#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\..\artifacts\publish\win-" + Arch
#endif
; The texts of this script, which "filecat-l10n setup" writes when the payload is built.
#ifndef TextDir
  #define TextDir "..\..\artifacts\publish\setup-text-desktop"
#endif
#define Windows11Build 22000
; Windows 10 version 1607 and Windows Server 2016.
#define Windows10v1607Build 14393

[Setup]
AppId={{6F3C2B5E-9A41-4E57-8C5E-1F2A3B4C5D6E}
AppName=FileCat
AppVersion={#AppVersion}
AppVerName=FileCat version {#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=Marek Střihavka
AppPublisherURL=https://www.filecat.eu/
AppSupportURL=https://www.filecat.eu/
DefaultDirName={autopf}\FileCat
DefaultGroupName=FileCat
DisableProgramGroupPage=yes
PrivilegesRequired=admin
; Setup speaks the language of the installation that it finds, or else that of Windows (/LANG=<name> chooses another one), and
; asks only when it has neither. AppVerName, the name in Windows' list of installed apps that winget reads, is the same in all.
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=yes
; The x64 package installs on Windows 10 version 1607 or later (D-58), Windows Server 2016 or later and Windows 11, and on
; ARM64 Windows 11, which runs it emulated (Windows 10 on ARM cannot run x64 programs, and x64compatible refuses it).
; The ARM64 package installs only on Windows 11, natively.
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
MinVersion=10.0.{#Windows11Build}
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.{#Windows10v1607Build}
#endif
LicenseFile=..\..\LICENSE
OutputDir=..\..\artifacts
OutputBaseFilename=FileCat-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\..\src\FileCat.App\Assets\filecat.ico
UninstallDisplayIcon={app}\FileCat.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; Force (I680): FileCat's window has windowless helpers (FileCat.exe --storage-cloud-query, FileCat.ShellHost.exe --serve)
; that Restart Manager can only shut down by force. With "yes", an upgrade or reinstall with FileCat open could not close
; them: silently it aborted (exit code 5), interactively it asked the user to close FileCat. Restart Manager still asks
; the window itself to close first. The uninstaller does not use Restart Manager; [Code] below closes FileCat for it.
CloseApplications=force
; A signed build (eng/Compile-WindowsInstaller.ps1 -Sign) names its sign tool and a fresh folder for the signed uninstaller.
#ifdef SignToolName
SignTool={#SignToolName}
SignedUninstaller=yes
SignedUninstallerDir={#SignedUninstallerDir}
#endif

; [Languages], each with FileCat's own texts in that language.
#include AddBackslash(TextDir) + "Languages.iss"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopShortcut}"; GroupDescription: "{cm:ShortcutsGroup}"; Flags: unchecked

[Files]
; For CheckInstalledFiles in [Code], which Setup runs from its own temporary folder. First, as Setup unpacks the files in
; this order.
Source: "{#PayloadDir}\FileCat.AdminLauncher.exe"; Flags: dontcopy
; The whole checked payload, which includes FileCat.AdminLauncher.exe beside FileCat.exe: FileCat opens its administrator
; window only through that launcher (release issue I644).
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "licenses\InnoSetup-6.7.1.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
; l10n: technical (the product's name alone)
Name: "{autoprograms}\FileCat"; Filename: "{app}\FileCat.exe"
; l10n: technical (the product's name alone)
Name: "{autodesktop}\FileCat"; Filename: "{app}\FileCat.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FileCat.exe"; Description: "{cm:StartFileCat}"; Flags: nowait postinstall skipifsilent

; No [UninstallDelete]: the uninstaller removes exactly the files this installer placed, then the folder once it is
; empty. The folder may be one the user chose that already held other files, and those must survive (release issue
; I15). FileCat writes nothing into its installation folder; settings, history, and journals live in the user profile
; and are intentionally kept.

; [Messages]: what Setup says when Windows is older than MinVersion.
#include AddBackslash(TextDir) + "DesktopMessages.iss"

[Code]
// Windows' code integrity check holds each program file that is new to the PC when it is first loaded, one after another:
// the first start after a fresh installation took half a minute or more. So before Setup's last page, FileCat's own
// launcher has every installed file checked, sixteen at a time and for two minutes at most (AdministratorLauncher.cpp;
// it starts nothing and changes no setting). Setup goes on whatever the result: FileCat then only starts more slowly.
// Setup runs as administrator, and ordinary accounts may write to an installation folder outside Program Files: so the
// launcher runs from Setup's temporary folder, not from there.
procedure CheckInstalledFiles;
var
  Status, FileName: String;
  Style: TNewProgressBarStyle;
  Started: Boolean;
  ResultCode: Integer;
begin
  Status := WizardForm.StatusLabel.Caption;
  FileName := WizardForm.FilenameLabel.Caption;
  Style := WizardForm.ProgressGauge.Style;
  WizardForm.StatusLabel.Caption := CustomMessage('WindowsCheckingFileCatsFilesSoThat');
  WizardForm.FilenameLabel.Caption := '';
  WizardForm.ProgressGauge.Style := npbstMarquee;
  try
    try
      ExtractTemporaryFile('FileCat.AdminLauncher.exe');
      // l10n: technical (an argument of FileCat's launcher)
      Started := Exec(ExpandConstant('{tmp}\FileCat.AdminLauncher.exe'), ExpandConstant('--check-files "{app}"'),
        ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
      if Started then
        // l10n: technical (a line of Setup's log)
        Log('Checked the installed files; result ' + IntToStr(ResultCode) + ' (0: all).')
      else
        // l10n: technical (a line of Setup's log)
        Log('Could not have the installed files checked: ' + SysErrorMessage(ResultCode));
    except
      // l10n: technical (a line of Setup's log)
      Log('Could not have the installed files checked: ' + GetExceptionMessage);
    end;
  finally
    WizardForm.ProgressGauge.Style := Style;
    WizardForm.StatusLabel.Caption := Status;
    WizardForm.FilenameLabel.Caption := FileName;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    CheckInstalledFiles;
end;

// I680: with FileCat open, the uninstaller removed the uninstall entry, yet FileCat kept running and every file it had
// loaded stayed in the folder. Before removing files, the uninstaller therefore closes the FileCat processes that run
// from this installation's folder: first as their windows' close button would (FileCat saves its workspace, or asks
// about running operations and unsaved changes), then by force. Other programs in the folder, and FileCat copies in
// other folders, are left alone.

const
  FileCatCloseWaitMs = 10000;

// The FileCat processes (FileCat.exe, FileCat.ShellHost.exe, FileCat.AdminLauncher.exe) running from this
// installation's folder, as taskkill arguments ('/PID 12 /PID 34'); '' when none runs, or when Windows Management
// Instrumentation cannot list them.
function RunningFileCatPids: String;
var
  Locator, Service, Processes, Process: Variant;
  AppDir, ImagePath: String;
  I, Count, Pid: Integer;
begin
  Result := '';
  AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    // l10n: technical (a query for Windows Management Instrumentation)
    Processes := Service.ExecQuery('SELECT ProcessId, ExecutablePath FROM Win32_Process WHERE Name LIKE ''FileCat%.exe''');
    Count := Processes.Count;
    for I := 0 to Count - 1 do
    begin
      Process := Processes.ItemIndex(I);
      try
        ImagePath := Process.ExecutablePath;
      except
        // A process that ended meanwhile, or one whose path Windows does not give.
        ImagePath := '';
      end;
      if (ImagePath <> '') and (AnsiUppercase(ExtractFileDir(ImagePath)) = AnsiUppercase(AppDir)) then
      begin
        Pid := Process.ProcessId;
        Result := Result + ' /PID ' + IntToStr(Pid);
      end;
    end;
  except
    // l10n: technical (a line of Setup's log)
    Log('Could not list the running FileCat processes: ' + GetExceptionMessage);
    Result := '';
  end;
  Result := Trim(Result);
end;

// Waits up to TimeoutMs for FileCat to end. Returns the processes still running ('' when none).
function WaitForFileCatToEnd(const TimeoutMs: Integer): String;
var
  Waited: Integer;
begin
  Waited := 0;
  Result := RunningFileCatPids;
  while (Result <> '') and (Waited < TimeoutMs) do
  begin
    Sleep(250);
    Waited := Waited + 250;
    Result := RunningFileCatPids;
  end;
end;

procedure CloseRunningFileCat;
var
  Pids, TaskKill, Status: String;
  Silent: Boolean;
  ResultCode: Integer;
begin
  Pids := RunningFileCatPids;
  if Pids = '' then
    Exit;
  Silent := UninstallSilent;
  if not Silent then
  begin
    Status := UninstallProgressForm.StatusLabel.Caption;
    UninstallProgressForm.StatusLabel.Caption := CustomMessage('ClosingFileCat');
  end;
  try
    TaskKill := ExpandConstant('{sys}\taskkill.exe');
    // l10n: technical (a line of Setup's log)
    Log('FileCat is running from this folder (' + Pids + '); asking it to close.');
    // Without /F, taskkill asks each window to close. The windowless helpers end when FileCat does.
    Exec(TaskKill, Pids, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    Pids := WaitForFileCatToEnd(FileCatCloseWaitMs);
    // Still running: FileCat may be asking about running operations or unsaved changes. An interactive uninstall lets
    // the user answer there; a silent one ends FileCat, as a silent Setup does (CloseApplications=force).
    while Pids <> '' do
    begin
      if Silent then
        Break;
      // (No line may start with #13#10: the preprocessor would read it as a directive.)
      if TaskDialogMsgBox(CustomMessage('FileCatStillRunning'),
        CustomMessage('ItMayAskingAboutRunningOperations') + #13#10#13#10 +
        CustomMessage('EndFileCatStopsItsRunningOperations'),
        mbInformation, MB_YESNO, [CustomMessage('CheckAgain'), CustomMessage('EndFileCat')], 0) <> IDYES then
        Break;
      Pids := WaitForFileCatToEnd(FileCatCloseWaitMs);
    end;
    if Pids <> '' then
    begin
      // l10n: technical (a line of Setup's log)
      Log('Ending FileCat (' + Pids + ').');
      Exec(TaskKill, '/F ' + Pids, '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      Pids := WaitForFileCatToEnd(5000);
    end;
    if Pids = '' then
      // l10n: technical (a line of Setup's log)
      Log('FileCat is closed.')
    else
      // l10n: technical (a line of Setup's log)
      Log('FileCat is still running (' + Pids + '); the files it uses stay in the folder.');
  finally
    if not Silent then
      UninstallProgressForm.StatusLabel.Caption := Status;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    CloseRunningFileCat;
end;
