; Compiled by tools/New-Release.ps1 with Inno Setup 6.7.3.
#ifndef AppVersion
  #error AppVersion must be supplied
#endif
#ifndef PublishDirectory
  #error PublishDirectory must be supplied
#endif
#ifndef ReleaseDirectory
  #error ReleaseDirectory must be supplied
#endif
#ifndef DesktopDirectoryConflict
  #error DesktopDirectoryConflict must be supplied
#endif
#ifndef DowngradeBlocked
  #error DowngradeBlocked must be supplied
#endif
#define Repository "https://github.com/galenblakeman/WinMon"
#ifndef NetworkServiceSetup
  #define NetworkServiceSetup "0"
#endif
#ifndef CollectionServiceSetup
  #define CollectionServiceSetup "0"
#endif
#if NetworkServiceSetup == "1"
  #ifndef NetworkServiceTask
    #error NetworkServiceTask must be supplied
  #endif
#endif
#if CollectionServiceSetup == "1"
  #ifndef CollectionServiceTask
    #error CollectionServiceTask must be supplied
  #endif
  #ifndef CollectionServiceNote
    #error CollectionServiceNote must be supplied
  #endif
  #ifndef CollectionServiceSetupFailed
    #error CollectionServiceSetupFailed must be supplied
  #endif
#endif
#ifndef SensorServiceSetup
  #define SensorServiceSetup "0"
#endif
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
  #ifndef ServicesNote
    #error ServicesNote must be supplied
  #endif
#endif
#if SensorServiceSetup == "1"
  #ifndef SensorServiceNote
    #error SensorServiceNote must be supplied
  #endif
  #ifndef SensorServiceTask
    #error SensorServiceTask must be supplied
  #endif
  #ifndef SensorServiceSetupFailed
    #error SensorServiceSetupFailed must be supplied
  #endif
  #ifndef PawnIoInstaller
    #error PawnIoInstaller must be supplied
  #endif
  #ifndef PawnIoSha256
    #error PawnIoSha256 must be supplied
  #endif
#endif

[Setup]
AppId={{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}
AppName=WinMon
AppVersion={#AppVersion}
AppPublisher=Galen Blakeman
AppPublisherURL={#Repository}
AppSupportURL={#Repository}/issues
AppUpdatesURL={#Repository}/releases
DefaultDirName={localappdata}\Programs\WinMon
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.14393
AppMutex=Local\WinMon.CpuMonitor
CloseApplications=no
RestartApplications=no
ChangesEnvironment=no
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\WinMon\Assets\WinMon.ico
UninstallDisplayIcon={app}\WinMon.exe
OutputDir={#ReleaseDirectory}
OutputBaseFilename=WinMon-{#AppVersion}-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; Flags: unchecked
#if NetworkServiceSetup == "1"
Name: "networkservice"; Description: "{#NetworkServiceTask}"; Flags: unchecked checkedonce
#endif
#if SensorServiceSetup == "1"
Name: "sensorservice"; Description: "{#SensorServiceTask}"; Flags: unchecked checkedonce
#endif

#if CollectionServiceSetup == "1"
Name: "collectionservice"; Description: "{#CollectionServiceTask}"; Flags: unchecked checkedonce
#endif

[CustomMessages]
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
ServicesNote={#ServicesNote}
#endif
#if SensorServiceSetup == "1"
SensorServiceNote={#SensorServiceNote}
#endif
#if CollectionServiceSetup == "1"
CollectionServiceSetupFailed={#CollectionServiceSetupFailed}
CollectionServiceNote={#CollectionServiceNote}
#endif
; BEGIN GENERATED SERVICE UNINSTALL MESSAGES
InstallerServiceUninstallCancel=Cancel
InstallerServiceUninstallCollection=Background collection / history
InstallerServiceUninstallContinue=Continue
InstallerServiceUninstallDeleteHistory=Delete recorded background history
InstallerServiceUninstallFailed=WinMon was uninstalled, but cleanup could not be completed for: {0}. You can remove remaining services from Windows Installed apps.
InstallerServiceUninstallNetwork=Network monitoring
InstallerServiceUninstallNote=Service removal affects all Windows users and other WinMon copies. History is kept unless selected for deletion. PawnIO will remain installed.
InstallerServiceUninstallRemove=Also remove WinMon services (requires administrator approval)
InstallerServiceUninstallSensor=Hardware sensors
InstallerServiceUninstallTitle=Uninstall WinMon
; END GENERATED SERVICE UNINSTALL MESSAGES
#if NetworkServiceSetup == "1"
NetworkServiceSetupFailed=WinMon was installed, but network monitoring could not be enabled. You can try again in Settings > Network.
#endif
#if SensorServiceSetup == "1"
SensorServiceSetupFailed={#SensorServiceSetupFailed}
#endif

[Files]
Source: "{#PublishDirectory}\WinMon.exe"; DestDir: "{app}"
; Refresh existing bundled tools for legacy updater validation without installing tools on fresh desktops.
Source: "{#PublishDirectory}\WinMon.Cli.exe"; DestDir: "{app}"; Flags: onlyifdestfileexists
Source: "{#PublishDirectory}\WinMon.Mcp.exe"; DestDir: "{app}"; Flags: onlyifdestfileexists
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
#if SensorServiceSetup == "1"
Source: "{#PawnIoInstaller}"; DestName: "PawnIO_setup.exe"; Flags: dontcopy
#endif

[Icons]
; Separate from the app's opt-in WinMon.lnk, whose presence enables launch hotkeys.
Name: "{userprograms}\WinMon\WinMon"; Filename: "{app}\WinMon.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\WinMon"; Filename: "{app}\WinMon.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\WinMon.exe"; Description: "Launch WinMon"; Flags: nowait postinstall skipifsilent

[Code]
const FileAttributeReparsePoint = $400;
const InvalidFileAttributes = $FFFFFFFF;
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
var
  RemoveServicesOnUninstall, DeleteBackgroundHistoryOnUninstall: Boolean;
  ServiceCleanupFailures: Integer;
  RemoveServicesCheckBox, DeleteHistoryCheckBox: TNewCheckBox;
#endif
#if SensorServiceSetup == "1"
var PawnIoRestartRequired: Boolean;
#endif
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
var
  ServicesNote: TNewStaticText;
  ServicesTasksMaximumHeight: Integer;

procedure InitializeWizard;
var Bottom: Integer;
begin
  ServicesNote := TNewStaticText.Create(WizardForm);
  ServicesNote.Parent := WizardForm.SelectTasksPage;
  ServicesNote.AutoSize := False;
  ServicesNote.WordWrap := True;
  ServicesNote.ShowAccelChar := False;
  ServicesNote.Left := WizardForm.TasksList.Left;
  ServicesNote.Width := WizardForm.TasksList.Width;
  ServicesNote.Caption := CustomMessage('ServicesNote');
#if SensorServiceSetup == "1"
  ServicesNote.Caption := ServicesNote.Caption + #13#10#13#10 + CustomMessage('SensorServiceNote');
#endif
#if CollectionServiceSetup == "1"
  ServicesNote.Caption := ServicesNote.Caption + #13#10#13#10 + CustomMessage('CollectionServiceNote');
#endif
  ServicesNote.AdjustHeight;
  Bottom := WizardForm.TasksList.Top + WizardForm.TasksList.Height;
  ServicesNote.Top := Bottom - ServicesNote.Height;
  WizardForm.TasksList.Height := ServicesNote.Top - WizardForm.TasksList.Top - ScaleY(12);
  ServicesTasksMaximumHeight := WizardForm.TasksList.Height;
end;

procedure CurPageChanged(CurPageID: Integer);
var Index, ItemHeight, ContentHeight: Integer;
begin
  if (CurPageID <> wpSelectTasks) or (WizardForm.TasksList.Items.Count = 0) then Exit;
  ContentHeight := ScaleY(4);
  for Index := 0 to WizardForm.TasksList.Items.Count - 1 do begin
    { LB_GETITEMHEIGHT includes wrapped rows and the current font/DPI. }
    ItemHeight := SendMessage(WizardForm.TasksList.Handle, $01A1, Index, 0);
    if ItemHeight <= 0 then Exit;
    ContentHeight := ContentHeight + ItemHeight;
  end;
  if ContentHeight > ServicesTasksMaximumHeight then ContentHeight := ServicesTasksMaximumHeight;
  WizardForm.TasksList.Height := ContentHeight;
  ServicesNote.Top := WizardForm.TasksList.Top + ContentHeight + ScaleY(12);
end;
#endif

function GetFileAttributes(Path: String): Cardinal; external 'GetFileAttributesW@kernel32.dll stdcall';

function SameOrNested(const First, Second: String): Boolean;
var Left, Right: String;
begin
  Left := AddBackslash(ExpandFileName(First)); Right := AddBackslash(ExpandFileName(Second));
  Result := (CompareText(Left, Right) = 0) or (CompareText(Copy(Left, 1, Length(Right)), Right) = 0) or (CompareText(Copy(Right, 1, Length(Left)), Left) = 0);
end;

function HasReparsePoint(const Directory: String): Boolean;
var Current, Parent: String; Attributes: Cardinal;
begin
  Result := False; Current := ExpandFileName(Directory);
  while Current <> '' do begin
    Attributes := GetFileAttributes(Current);
    if (Attributes <> InvalidFileAttributes) and ((Attributes and FileAttributeReparsePoint) <> 0) then begin Result := True; Exit; end;
    Parent := RemoveBackslashUnlessRoot(ExtractFileDir(Current));
    if CompareText(Parent, Current) = 0 then Exit;
    Current := Parent;
  end;
end;

function HasConflictingDirectory(const Directory: String): Boolean;
var Installed, DesktopDirectory: String; LegacyCompanions: Boolean;
begin
  Result := HasReparsePoint(Directory);
  if Result then Exit;
  LegacyCompanions := FileExists(AddBackslash(Directory) + 'WinMon.Cli.exe') or FileExists(AddBackslash(Directory) + 'WinMon.Mcp.exe');
  if LegacyCompanions and (not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}_is1', 'InstallLocation', DesktopDirectory) or (CompareText(RemoveBackslashUnlessRoot(ExpandFileName(Directory)), RemoveBackslashUnlessRoot(ExpandFileName(DesktopDirectory))) <> 0)) then begin Result := True; Exit; end;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C69DAA2-DA6F-4952-BBE8-8AD1FDC6E2B9}_is1', 'InstallLocation', Installed) and SameOrNested(Directory, Installed) then begin Result := True; Exit; end;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}_is1', 'InstallLocation', Installed) and SameOrNested(Directory, Installed) then Result := True;
end;

function NextVersionPart(var Value: String): Integer;
var Separator: Integer; Part: String;
begin
  Separator := Pos('.', Value);
  if Separator = 0 then begin Part := Value; Value := ''; end
  else begin Part := Copy(Value, 1, Separator - 1); Delete(Value, 1, Separator); end;
  Result := StrToIntDef(Part, -1);
end;

function IsDowngrade: Boolean;
var Existing, Candidate: String; Index: Integer; OldPart, NewPart: Integer;
begin
  Result := False;
  if not RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}_is1', 'DisplayVersion', Existing) then Exit;
  Candidate := '{#AppVersion}';
  for Index := 1 to 3 do begin
    OldPart := NextVersionPart(Existing); NewPart := NextVersionPart(Candidate);
    if (OldPart < 0) or (NewPart < 0) then Exit;
    if NewPart < OldPart then begin Result := True; Exit; end;
    if NewPart > OldPart then Exit;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := (CurPageID <> wpSelectDir) or not HasConflictingDirectory(WizardDirValue);
  if not Result then SuppressibleMsgBox('{#DesktopDirectoryConflict}', mbError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if HasConflictingDirectory(WizardDirValue) then Result := '{#DesktopDirectoryConflict}';
  if (Result = '') and IsDowngrade then Result := '{#DowngradeBlocked}';
end;

#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
procedure InstallOptionalService(const TaskName, Argument, FailureMessage: String);
var
  ResultCode: Integer;
  Succeeded: Boolean;
begin
  if not WizardIsTaskSelected(TaskName) then Exit;
  Succeeded := False;
  try
    if ExecAsOriginalUser(ExpandConstant('{app}\WinMon.exe'), Argument,
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      Succeeded := ResultCode = 0;
  except
    Log(GetExceptionMessage);
  end;
  if not Succeeded then
  begin
    Log(CustomMessage(FailureMessage));
    if not WizardSilent then
      SuppressibleMsgBox(CustomMessage(FailureMessage), mbError, MB_OK, IDOK);
  end;
end;
#endif

#if SensorServiceSetup == "1"
function IsPawnIoInstalled: Boolean;
var Name, Version: String;
begin
  Result := RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO', 'DisplayName', Name) and
    (Name = 'PawnIO') and
    RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO', 'DisplayVersion', Version) and
    (Version <> '');
end;

function NeedRestart: Boolean;
begin
  Result := PawnIoRestartRequired;
end;

procedure InstallHardwareSensors;
var Path: String; ResultCode: Integer; Succeeded: Boolean;
begin
  if not WizardIsTaskSelected('sensorservice') then Exit;
  Succeeded := False;
  try
    if IsPawnIoInstalled then Succeeded := True
    else begin
      ExtractTemporaryFile('PawnIO_setup.exe');
      Path := ExpandConstant('{tmp}\PawnIO_setup.exe');
      if CompareText(GetSHA256OfFile(Path), '{#PawnIoSha256}') <> 0 then
        RaiseException('PawnIO installer SHA-256 mismatch.');
      if ShellExec('runas', Path, '-install -silent', ExpandConstant('{tmp}'), SW_HIDE,
        ewWaitUntilTerminated, ResultCode) then begin
        Log(Format('PawnIO setup exit code: %d', [ResultCode]));
        if ResultCode = 3010 then PawnIoRestartRequired := True;
        Succeeded := ((ResultCode = 0) or (ResultCode = 3010)) and IsPawnIoInstalled;
      end else Log(Format('PawnIO setup launch failed: %d', [ResultCode]));
    end;
  except
    Log(GetExceptionMessage);
  end;
  if Succeeded then
    InstallOptionalService('sensorservice', '--install-sensor-service', 'SensorServiceSetupFailed')
  else begin
    Log(CustomMessage('SensorServiceSetupFailed'));
    if not WizardSilent then
      SuppressibleMsgBox(CustomMessage('SensorServiceSetupFailed'), mbError, MB_OK, IDOK);
  end;
end;
#endif

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  if FileExists(ExpandConstant('{app}\WinMon.Cli.exe')) or FileExists(ExpandConstant('{app}\WinMon.Mcp.exe')) then
    Log('Legacy bundled CLI or MCP executable preserved; install standalone tools before removing these copies.');
#if NetworkServiceSetup == "1"
  InstallOptionalService('networkservice', '--install-network-service', 'NetworkServiceSetupFailed');
#endif
#if SensorServiceSetup == "1"
  InstallHardwareSensors;
#endif
#if CollectionServiceSetup == "1"
  InstallOptionalService('collectionservice', '--install-collection-service', 'CollectionServiceSetupFailed');
#endif
end;

procedure RemoveLegacyCliPath;
var Owned, Directory, Current, Remaining, Item, Updated: String; Separator: Integer; First, Last: Boolean;
begin
  Directory := ExpandConstant('{app}');
  if not RegQueryStringValue(HKCU, 'Software\WinMon', 'CliPathDirectory', Owned) or
    (CompareText(RemoveBackslashUnlessRoot(ExpandFileName(Owned)), RemoveBackslashUnlessRoot(ExpandFileName(Directory))) <> 0) then Exit;
  if RegQueryStringValue(HKCU, 'Environment', 'Path', Current) then begin
    Remaining := Current; Updated := ''; First := True;
    repeat
      Separator := Pos(';', Remaining);
      if Separator = 0 then begin Item := Remaining; Remaining := ''; Last := True; end
      else begin Item := Copy(Remaining, 1, Separator - 1); Delete(Remaining, 1, Separator); Last := False; end;
      if CompareText(Trim(Item), Owned) <> 0 then begin
        if not First then Updated := Updated + ';';
        Updated := Updated + Item; First := False;
      end;
    until Last;
    if (Updated <> Current) and not RegWriteExpandStringValue(HKCU, 'Environment', 'Path', Updated) then begin
      Log('Could not remove the legacy installer-owned CLI PATH entry; leaving its ownership record for manual cleanup.');
      Exit;
    end;
  end;
  if not RegDeleteValue(HKCU, 'Software\WinMon', 'CliPathDirectory') then
    Log('Could not remove the legacy CLI PATH ownership record.');
end;

#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
function HasUninstallOption(const Name: String): Boolean;
var I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/' + Name) = 0 then begin Result := True; Exit; end;
end;

procedure InitializeServiceUninstallOptions(KeepServices, DeleteHistory: Boolean);
begin
  RemoveServicesOnUninstall := not KeepServices;
  DeleteBackgroundHistoryOnUninstall := RemoveServicesOnUninstall and DeleteHistory;
  ServiceCleanupFailures := 0;
end;

procedure ServiceRemovalSelectionChanged(Sender: TObject);
begin
  DeleteHistoryCheckBox.Enabled := RemoveServicesCheckBox.Checked;
  if not DeleteHistoryCheckBox.Enabled then DeleteHistoryCheckBox.Checked := False;
end;

function SelectServiceUninstallOptions: Boolean;
var Form: TSetupForm; Note: TNewStaticText; ContinueButton, CancelButton: TNewButton; W: Integer;
begin
  Form := CreateCustomForm(520, 245, False, True);
  try
    Form.Caption := CustomMessage('InstallerServiceUninstallTitle');
    Note := TNewStaticText.Create(Form);
    Note.Parent := Form; Note.AutoSize := False; Note.WordWrap := True;
    Note.SetBounds(ScaleX(16), ScaleY(16), Form.ClientWidth - ScaleX(32), ScaleY(75));
    Note.Caption := CustomMessage('InstallerServiceUninstallNote');
    RemoveServicesCheckBox := TNewCheckBox.Create(Form);
    RemoveServicesCheckBox.Parent := Form;
    RemoveServicesCheckBox.SetBounds(ScaleX(16), ScaleY(100), Form.ClientWidth - ScaleX(32), ScaleY(36));
    RemoveServicesCheckBox.Caption := CustomMessage('InstallerServiceUninstallRemove');
    RemoveServicesCheckBox.Checked := RemoveServicesOnUninstall;
    RemoveServicesCheckBox.OnClick := @ServiceRemovalSelectionChanged;
    DeleteHistoryCheckBox := TNewCheckBox.Create(Form);
    DeleteHistoryCheckBox.Parent := Form;
    DeleteHistoryCheckBox.SetBounds(ScaleX(36), ScaleY(144), Form.ClientWidth - ScaleX(52), ScaleY(36));
    DeleteHistoryCheckBox.Caption := CustomMessage('InstallerServiceUninstallDeleteHistory');
    DeleteHistoryCheckBox.Checked := DeleteBackgroundHistoryOnUninstall;
    ServiceRemovalSelectionChanged(nil);
    ContinueButton := TNewButton.Create(Form); ContinueButton.Parent := Form;
    ContinueButton.Caption := CustomMessage('InstallerServiceUninstallContinue');
    ContinueButton.ModalResult := mrOk; ContinueButton.Default := True;
    CancelButton := TNewButton.Create(Form); CancelButton.Parent := Form;
    CancelButton.Caption := CustomMessage('InstallerServiceUninstallCancel');
    CancelButton.ModalResult := mrCancel; CancelButton.Cancel := True;
    W := Form.CalculateButtonWidth([ContinueButton.Caption, CancelButton.Caption]);
    ContinueButton.SetBounds(Form.ClientWidth - 2 * W - ScaleX(24), Form.ClientHeight - ScaleY(40), W, ScaleY(24));
    CancelButton.SetBounds(Form.ClientWidth - W - ScaleX(16), ContinueButton.Top, W, ScaleY(24));
    Form.ActiveControl := RemoveServicesCheckBox;
    Result := Form.ShowModal() = mrOk;
    if Result then begin
      RemoveServicesOnUninstall := RemoveServicesCheckBox.Checked;
      DeleteBackgroundHistoryOnUninstall := RemoveServicesOnUninstall and DeleteHistoryCheckBox.Checked;
    end;
  finally
    Form.Free;
  end;
end;

function InitializeUninstall: Boolean;
begin
  InitializeServiceUninstallOptions(HasUninstallOption('KEEPSERVICES'), HasUninstallOption('DELETEBACKGROUNDHISTORY'));
  Result := True;
  if not UninstallSilent then Result := SelectServiceUninstallOptions;
end;

procedure RemoveInstalledServices;
var Command: String; Code: Integer;
begin
  if not RemoveServicesOnUninstall then Exit;
  Command := '--uninstall-services';
  if DeleteBackgroundHistoryOnUninstall then Command := '--uninstall-services-and-history';
  Log('Removing WinMon services before desktop files; command=' + Command);
  if not Exec(ExpandConstant('{app}\WinMon.exe'), Command, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, Code) then
    ServiceCleanupFailures := 7
  else if (Code < 0) or (Code > 7) then ServiceCleanupFailures := 7
  else ServiceCleanupFailures := Code;
end;

procedure ReportServiceCleanup;
var Names, Message: String;
begin
  if ServiceCleanupFailures = 0 then Exit;
  Names := '';
  if (ServiceCleanupFailures and 1) <> 0 then Names := CustomMessage('InstallerServiceUninstallNetwork');
  if (ServiceCleanupFailures and 2) <> 0 then begin
    if Names <> '' then Names := Names + ', ';
    Names := Names + CustomMessage('InstallerServiceUninstallSensor');
  end;
  if (ServiceCleanupFailures and 4) <> 0 then begin
    if Names <> '' then Names := Names + ', ';
    Names := Names + CustomMessage('InstallerServiceUninstallCollection');
  end;
  Message := CustomMessage('InstallerServiceUninstallFailed');
  StringChangeEx(Message, '{0}', Names, True);
  Log(Message);
  if not UninstallSilent then MsgBox(Message, mbInformation, MB_OK);
end;
#endif

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command, Executable, Shortcut: String;
  Shell, Link: Variant;
begin
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
  if CurUninstallStep = usPostUninstall then ReportServiceCleanup;
#endif
  if CurUninstallStep <> usUninstall then Exit;
#if (NetworkServiceSetup == "1") || (SensorServiceSetup == "1") || (CollectionServiceSetup == "1")
  RemoveInstalledServices;
#endif
  RemoveLegacyCliPath;
  Executable := ExpandConstant('{app}\WinMon.exe');
  { A different portable/installed copy may own the shared startup entry. }
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinMon', Command) then
    if CompareText(Command, '"' + Executable + '"') = 0 then
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'WinMon');
  Shortcut := ExpandConstant('{userprograms}\WinMon.lnk');
  if FileExists(Shortcut) then
  begin
    try
      Shell := CreateOleObject('WScript.Shell');
      Link := Shell.CreateShortcut(Shortcut);
      if CompareText(Link.TargetPath, Executable) = 0 then DeleteFile(Shortcut);
    except
      Log('Could not inspect the optional launch shortcut; leaving it in place.');
    end;
  end;
  { User preferences (including portable settings) are deliberately preserved. }
end;
