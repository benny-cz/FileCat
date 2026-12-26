; ADR-15 per-machine Setup for the console payload. The desktop has a separate installation and uninstall log.
#ifndef AppVersion
  #define AppVersion "0.1.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef PayloadDir
  #define PayloadDir "..\..\artifacts\publish\win-" + Arch + "-terminal"
#endif
; The texts of this script, which "filecat-l10n setup" writes when the payload is built.
#ifndef TextDir
  #define TextDir "..\..\artifacts\publish\setup-text-terminal"
#endif
#define TerminalId "D1370F8A-1070-46C7-8E0C-51EC5729C4B6"

[Setup]
AppId={{{#TerminalId}}
AppName=FileCat Terminal
AppVersion={#AppVersion}
AppVerName=FileCat Terminal version {#AppVersion}
VersionInfoVersion={#AppVersion}
AppPublisher=Marek Střihavka
AppPublisherURL=https://www.filecat.eu/
AppSupportURL=https://www.filecat.eu/
DefaultDirName={autopf}\FileCat Terminal
DefaultGroupName=FileCat Terminal
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=admin
; Setup speaks the language of the installation that it finds, or else that of Windows (/LANG=<name> chooses another one), and
; asks only when it has neither. AppVerName, the name in Windows' list of installed apps that winget reads, is the same in all.
ShowLanguageDialog=auto
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
MinVersion=10.0.22000
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.14393
#endif
LicenseFile=..\..\LICENSE
OutputDir=..\..\artifacts
OutputBaseFilename=filecat-tui-{#AppVersion}-win-{#Arch}-setup
SetupIconFile=..\..\src\FileCat.App\Assets\filecat.ico
UninstallDisplayIcon={app}\filecat-tui.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=no
RestartApplications=no
ChangesEnvironment=yes
#ifdef SignToolName
SignTool={#SignToolName}
SignedUninstaller=yes
SignedUninstallerDir={#SignedUninstallerDir}
#endif

; [Languages], each with FileCat's own texts in that language.
#include AddBackslash(TextDir) + "Languages.iss"

[Tasks]
Name: "commandpath"; Description: "{cm:AddFilecatTuiToPathNew}"

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "licenses\InnoSetup-6.7.1.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
; l10n: technical (the product's name alone)
Name: "{autoprograms}\FileCat Terminal"; Filename: "{app}\filecat-tui.exe"; WorkingDir: "{app}"
; l10n: technical (the product's name with a message behind it)
Name: "{autoprograms}\FileCat Terminal ({cm:ShortcutAdministratorReadOnly})"; Filename: "{app}\filecat-tui-admin.exe"; WorkingDir: "{sys}"

[Code]
// l10n: technical (names of keys in the registry)
const
  MachineEnvironment = 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  CommandOwner = 'SOFTWARE\FileCat\TerminalSetup';
  CommandValue = 'PathEntryAdded';
  ProductUninstallKey = 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{{#TerminalId}}_is1';

function RegGetValue(Root: LongInt; SubKey, ValueName: String; Flags: LongWord;
  var ValueType: LongWord; Data: LongWord; var DataSize: LongWord): LongInt;
  // l10n: technical (a function of a Windows library)
  external 'RegGetValueW@advapi32.dll stdcall';

function GetFileAttributes(Path: String): LongWord;
  // l10n: technical (a function of a Windows library)
  external 'GetFileAttributesW@kernel32.dll stdcall';

function HasLinkedComponent(Path: String): Boolean;
var
  Flags: LongWord;
  Parent: String;
begin
  Result := True;
  while Path <> '' do
  begin
    Flags := GetFileAttributes(Path);
    if (Flags <> $FFFFFFFF) and ((Flags and $0400) <> 0) then exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then break;
    Path := Parent;
  end;
  Result := False;
end;

function WriteMachinePath(const Value: String): Boolean;
var
  ValueType, Size: LongWord;
begin
  Size := 0;
  Result := False;
  { Read the type without expanding the stored text. Keep REG_SZ and REG_EXPAND_SZ distinct. }
  if RegGetValue(LongInt($80000002), MachineEnvironment, 'Path', $10000006, ValueType, 0, Size) <> 0 then
    exit;
  if ValueType = 1 then
    Result := RegWriteStringValue(HKLM, MachineEnvironment, 'Path', Value)
  else if ValueType = 2 then
    Result := RegWriteExpandStringValue(HKLM, MachineEnvironment, 'Path', Value);
end;

procedure SplitPath(const WholePath: String; var Chunks: TArrayOfString);
var
  Start, Index, Count: Integer;
begin
  Start := 1;
  Count := 0;
  for Index := 1 to Length(WholePath) do
    if WholePath[Index] = ';' then
    begin
      SetArrayLength(Chunks, Count + 1);
      Chunks[Count] := Copy(WholePath, Start, Index - Start);
      Count := Count + 1;
      Start := Index + 1;
    end;
  SetArrayLength(Chunks, Count + 1);
  Chunks[Count] := Copy(WholePath, Start, Length(WholePath) - Start + 1);
end;

function ContainsPath(const WholePath, Entry: String): Boolean;
var
  I: Integer;
  Chunks: TArrayOfString;
  Part: String;
begin
  Result := True;
  SplitPath(WholePath, Chunks);
  for I := 0 to GetArrayLength(Chunks) - 1 do
  begin
    Part := RemoveQuotes(Trim(Chunks[I]));
    if CompareText(RemoveBackslashUnlessRoot(Part), Entry) = 0 then exit;
  end;
  Result := False;
end;

procedure AddCommandToPath;
var
  Entry, MachinePath: String;
  Code: Integer;
begin
  Entry := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  { Only the default location under Program Files belongs in the per-machine command search path. }
  // l10n: technical (a folder with the product's name)
  if CompareText(Entry, ExpandConstant('{autopf}\FileCat Terminal')) <> 0 then exit;
  if HasLinkedComponent(Entry) then exit;
  if not RegQueryStringValue(HKLM, MachineEnvironment, 'Path', MachinePath) then exit;
  if ContainsPath(MachinePath, Entry) then exit;
  { Check the original user's command resolution too, including a ZIP on their PATH. }
  if not ExecAsOriginalUser(ExpandConstant('{sys}\where.exe'), 'filecat-tui', ExpandConstant('{sys}'),
    SW_HIDE, ewWaitUntilTerminated, Code) then exit;
  if Code <> 1 then
  begin
    // l10n: technical (a line of Setup's log)
    Log('Existing command or command lookup failure. PATH is left as found.');
    exit;
  end;
  { Record ownership only for this exact path and only when this installer adds it. }
  if RegWriteStringValue(HKLM, CommandOwner, CommandValue, Entry) then
    if not WriteMachinePath(MachinePath + ';' + Entry) then
      RegDeleteValue(HKLM, CommandOwner, CommandValue);
end;

procedure RemoveOwnedPath;
var
  Entry, MachinePath, Kept: String;
  I, At: Integer;
  Chunks: TArrayOfString;
begin
  if not RegQueryStringValue(HKLM, CommandOwner, CommandValue, Entry) then exit;
  if Entry <> RemoveBackslashUnlessRoot(ExpandConstant('{app}')) then exit;
  if not RegQueryStringValue(HKLM, MachineEnvironment, 'Path', MachinePath) then exit;
  SplitPath(MachinePath, Chunks);
  At := -1;
  for I := 0 to GetArrayLength(Chunks) - 1 do
    if Chunks[I] = Entry then
    begin
      { Multiple identical entries have ambiguous ownership. }
      if At <> -1 then exit;
      At := I;
    end;
  if At <> -1 then
  begin
    Kept := '';
    for I := 0 to GetArrayLength(Chunks) - 1 do
      if I <> At then
      begin
        if (I > 0) and not ((I = 1) and (At = 0)) then Kept := Kept + ';';
        Kept := Kept + Chunks[I];
      end;
    if not WriteMachinePath(Kept) then exit;
  end;
  RegDeleteValue(HKLM, CommandOwner, CommandValue);
end;

function RunningOrUnknown: Boolean;
var
  Locator, Service, Processes, Process: Variant;
  I: Integer;
  AppDir, Image: String;
begin
  Result := True;
  AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\CIMV2');
    // l10n: technical (a query for Windows Management Instrumentation)
    Processes := Service.ExecQuery('SELECT ExecutablePath FROM Win32_Process WHERE ' +
      'Name = ''filecat-tui.exe'' OR Name = ''filecat-archive-worker.exe''');
    for I := 0 to Processes.Count - 1 do
    begin
      Process := Processes.ItemIndex(I);
      if VarIsNull(Process.ExecutablePath) then exit;
      Image := Process.ExecutablePath;
      if CompareText(ExtractFileDir(Image), AppDir) = 0 then exit;
    end;
    Result := False;
  except
    // l10n: technical (a line of Setup's log)
    Log('Could not verify that FileCat Terminal and its worker have stopped.');
  end;
end;

function DirectoryHasFiles(const Directory: String): Boolean;
var
  Entry: TFindRec;
begin
  Result := False;
  if not FindFirst(AddBackslash(Directory) + '*', Entry) then exit;
  try
    repeat
      if (Entry.Name <> '.') and (Entry.Name <> '..') then
      begin
        Result := True;
        exit;
      end;
    until not FindNext(Entry);
  finally
    FindClose(Entry);
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  AppDir, PreviouslyInstalled: String;
begin
  Result := '';
  AppDir := RemoveBackslashUnlessRoot(ExpandConstant('{app}'));
  if HasLinkedComponent(AppDir) then
  begin
    Result := CustomMessage('ChooseLocalInstallationDirectoryWithoutLinks');
    exit;
  end;
  if not DirectoryHasFiles(AppDir) then exit;
  if not RegQueryStringValue(HKLM, ProductUninstallKey, 'InstallLocation', PreviouslyInstalled) or
    (CompareText(RemoveBackslashUnlessRoot(PreviouslyInstalled), AppDir) <> 0) then
  begin
    Result := CustomMessage('ChooseEmptyDirectoryExistingFileCatTerminal');
    exit;
  end;
  if RunningOrUnknown then Result := CustomMessage('CloseInstalledFileCatTerminalItsArchive');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then exit;
  if WizardIsTaskSelected('commandpath') then AddCommandToPath
  else RemoveOwnedPath;
end;

function InitializeUninstall: Boolean;
begin
  if HasLinkedComponent(ExpandConstant('{app}')) then
  begin
    // l10n: technical (a line of Setup's log)
    Log('Restore the original FileCat Terminal installation directory before uninstalling.');
    if not UninstallSilent then
      MsgBox(CustomMessage('RestoreOriginalFileCatTerminalInstallation'), mbError, MB_OK);
    Result := False;
    exit;
  end;
  Result := not RunningOrUnknown;
  if not Result then
  begin
    // l10n: technical (a line of Setup's log)
    Log('Close the installed FileCat Terminal and its archive worker, then retry uninstall.');
    if not UninstallSilent then
      MsgBox(CustomMessage('CloseInstalledFileCatTerminalBeforeUninstall'), mbError, MB_OK);
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usPostUninstall then RemoveOwnedPath;
end;
