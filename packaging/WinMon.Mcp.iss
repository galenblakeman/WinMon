; Compiled by tools/New-Release.ps1 with Inno Setup 6.7.3.
#ifndef AppVersion
  #error AppVersion must be supplied
#endif
#ifndef McpPublishDirectory
  #error McpPublishDirectory must be supplied
#endif
#ifndef McpCodexTask
  #error McpCodexTask must be supplied
#endif
#ifndef McpClaudeTask
  #error McpClaudeTask must be supplied
#endif
#ifndef McpRegistrationHelp
  #error McpRegistrationHelp must be supplied
#endif
#ifndef McpRegistrationFailed
  #error McpRegistrationFailed must be supplied
#endif
#ifndef McpClaudeNotFound
  #error McpClaudeNotFound must be supplied
#endif
#ifndef McpClaudeFailed
  #error McpClaudeFailed must be supplied
#endif
#ifndef McpClaudeConflict
  #error McpClaudeConflict must be supplied
#endif
#ifndef McpLogPath
  #error McpLogPath must be supplied
#endif
#ifndef McpCopyCommand
  #error McpCopyCommand must be supplied
#endif
#ifndef McpOpenLog
  #error McpOpenLog must be supplied
#endif
#ifndef McpClose
  #error McpClose must be supplied
#endif
#ifndef McpCleanupSkipped
  #error McpCleanupSkipped must be supplied
#endif
#ifndef McpDirectoryConflict
  #error McpDirectoryConflict must be supplied
#endif
#ifndef DowngradeBlocked
  #error DowngradeBlocked must be supplied
#endif
#ifndef ReleaseDirectory
  #error ReleaseDirectory must be supplied
#endif

[Setup]
AppId={{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}
AppName=WinMon MCP
AppVersion={#AppVersion}
AppPublisher=Galen Blakeman
AppPublisherURL=https://github.com/galenblakeman/WinMon
AppSupportURL=https://github.com/galenblakeman/WinMon/issues
AppUpdatesURL=https://github.com/galenblakeman/WinMon/releases
DefaultDirName={localappdata}\Programs\WinMon MCP
PrivilegesRequired=lowest
SetupLogging=yes
UninstallLogging=yes
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.14393
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\src\WinMon\Assets\WinMon.ico
UninstallDisplayIcon={app}\WinMon.Mcp.exe
OutputDir={#ReleaseDirectory}
OutputBaseFilename=WinMon-Mcp-{#AppVersion}-Setup-x64
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Tasks]
Name: "codex"; Description: "{#McpCodexTask}"; GroupDescription: "{#McpRegistrationHelp}"; Flags: unchecked checkedonce
Name: "claude"; Description: "{#McpClaudeTask}"; Flags: unchecked checkedonce

[Files]
Source: "{#McpPublishDirectory}\WinMon.Mcp.exe"; DestDir: "{app}"
Source: "{#McpPublishDirectory}\claude-code-plugin\*"; DestDir: "{app}\claude-code-plugin"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Code]
#include "InstallDirectoryChecks.iss"

function ConflictsWithRegisteredProduct(const Directory: String): Boolean;
var Installed: String;
begin
  Result := False;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{D736D24F-6A1E-4FD4-AC66-790F93DC61B4}_is1', 'InstallLocation', Installed) and SameOrNested(Directory, Installed) then begin Result := True; Exit; end;
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C69DAA2-DA6F-4952-BBE8-8AD1FDC6E2B9}_is1', 'InstallLocation', Installed) and SameOrNested(Directory, Installed) then begin Result := True; Exit; end;
end;

#include "VersionComparison.iss"

function HasConflictingDirectory(const Directory: String): Boolean;
begin
  Result := HasReparsePoint(Directory) or ConflictsWithRegisteredProduct(Directory) or FileExists(AddBackslash(Directory) + 'WinMon.exe') or FileExists(AddBackslash(Directory) + 'WinMon.Cli.exe');
end;

#define UninstallKey "Software\Microsoft\Windows\CurrentVersion\Uninstall\{9A78FCFC-CCEE-4D67-9FFB-CA1DA6E1DDE0}_is1"
#define DirectoryConflict McpDirectoryConflict
#include "InstallGuards.iss"

var ClaudeCli, ClaudeDetail: String;

procedure ReadClaudeOutput(const S: String; const Error, FirstLine: Boolean);
begin
  Log(S);
  if Error then Exit;
  if Pos('Claude Code CLI: ', S) = 1 then
    ClaudeCli := Copy(S, Length('Claude Code CLI: ') + 1, Length(S))
  else if Trim(S) <> '' then
    ClaudeDetail := ClaudeDetail + S + #13#10;
end;

function PowerShellQuote(Value: String): String;
begin
  StringChangeEx(Value, #39, #39#39, True);
  Result := #39 + Value + #39;
end;

function ClaudeCommand(const Arguments: String): String;
begin
  if ClaudeCli = '' then Result := 'claude ' + Arguments
  else Result := '& ' + PowerShellQuote(ClaudeCli) + ' ' + Arguments;
end;

procedure CopyText(const Value: String);
var Edit: TNewEdit;
begin
  Edit := TNewEdit.Create(WizardForm);
  try
    Edit.Visible := False;
    Edit.Parent := WizardForm;
    Edit.Text := Value;
    Edit.SelectAll;
    SendMessage(Edit.Handle, $0301, 0, 0); { WM_COPY }
  finally
    Edit.Free;
  end;
end;

procedure ShowClaudeFailure(const ResultCode: Integer; const Command: String);
var Instruction, Text, LogPath: String; Choice, ErrorCode: Integer;
begin
  case ResultCode of
    10: Instruction := '{#McpClaudeConflict}';
    11: Instruction := '{#McpClaudeNotFound}';
    else Instruction := '{#McpClaudeFailed}';
  end;
  LogPath := '{#McpLogPath}';
  StringChangeEx(LogPath, '{0}', ExpandConstant('{log}'), True);
  Text := Command + #13#10#13#10 + LogPath;
  if (ResultCode <> 10) and (ResultCode <> 11) and (ClaudeDetail <> '') then
    Text := ClaudeDetail + #13#10 + Text;
  repeat
    Choice := SuppressibleTaskDialogMsgBox(Instruction, Text, mbError, MB_YESNOCANCEL, ['{#McpCopyCommand}',
      '{#McpOpenLog}', '{#McpClose}'], 0, IDCANCEL);
    if Choice = IDYES then CopyText(Command);
    if Choice = IDNO then ShellExec('open', ExpandConstant('{log}'), '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
  until (Choice <> IDYES) and (Choice <> IDNO);
end;

procedure LogRegistrationFailure(const Client, Operation: String; Started: Boolean; ResultCode: Integer);
var Reason: String;
begin
  if not Started then begin
    Log('WinMon MCP ' + Operation + ' could not start for ' + Client + ' (Windows error ' +
      IntToStr(ResultCode) + ', ' + SysErrorMessage(ResultCode) + ').');
    Exit;
  end;
  case ResultCode of
    10: Reason := 'A conflicting or unverified registration was preserved.';
    11: if Client = 'claude' then Reason := 'The Claude Code CLI was not found. Install Claude Code first.'
        else Reason := 'The client CLI could not be located or started.';
    12: Reason := 'The registration could not be inspected, changed, or verified.';
    64: Reason := 'The registration helper received invalid arguments.';
    else Reason := 'The registration helper failed.';
  end;
  Log('WinMon MCP ' + Operation + ' failed for ' + Client + ' (exit ' + IntToStr(ResultCode) + '). ' + Reason);
end;

procedure RegisterClient(const Client: String);
var ResultCode: Integer; Message, Executable, Params, Command: String; Started: Boolean;
begin
  ResultCode := -1; Started := False;
  Executable := ExpandConstant('{app}\WinMon.Mcp.exe');
  Params := '--installer-registration ' + Client + ' --install-path "' + Executable + '"';
  try
    if IsAdmin then begin
      Log('Elevated setup is using the original user for MCP registration; only the helper exit code is available.');
      Started := ExecAsOriginalUser(Executable, Params, ExpandConstant('{app}'), SW_HIDE,
        ewWaitUntilTerminated, ResultCode);
    end else if Client = 'claude' then
      Started := ExecAndLogOutput(Executable, Params, ExpandConstant('{app}'), SW_SHOWNORMAL,
        ewWaitUntilTerminated, ResultCode, @ReadClaudeOutput)
    else
      Started := ExecAndLogOutput(Executable, Params, ExpandConstant('{app}'), SW_SHOWNORMAL,
        ewWaitUntilTerminated, ResultCode, nil);
  except
    Log('WinMon MCP registration raised an exception for ' + Client + ': ' + GetExceptionMessage);
  end;
  if not (Started and (ResultCode = 0)) then begin
    LogRegistrationFailure(Client, 'registration', Started, ResultCode);
    if Client = 'codex' then begin
      Log('Inspect any existing entry first: codex mcp get winmon');
      Log('Manual registration: codex mcp add winmon -- "' + Executable + '"');
    end else begin
      Command := ClaudeCommand('mcp add --scope user --transport stdio winmon -- ' + PowerShellQuote(Executable));
      Log('Run these commands in PowerShell.');
      Log('Inspect any existing entry first: ' + ClaudeCommand('mcp get winmon'));
      Log('Manual user registration: ' + Command);
    end;
    Log('Preserve existing custom settings before changing a conflicting entry; restart client sessions after registration.');
    if (Client = 'claude') and not WizardSilent then begin
      if Started and (ResultCode = 10) then Command := ClaudeCommand('mcp get winmon');
      if not Started then ResultCode := -1;
      ShowClaudeFailure(ResultCode, Command);
    end else if not WizardSilent then begin
      Message := '{#McpRegistrationFailed}';
      StringChangeEx(Message, '{0}', Client, True);
      SuppressibleMsgBox(Message, mbError, MB_OK, IDOK);
    end;
  end;
end;

procedure UnregisterClient(const Client: String);
var ResultCode: Integer; Started: Boolean; Message, Executable, Params: String;
begin
  if IsAdmin then begin
    Log('WinMon MCP registration cleanup skipped for ' + Client + ' because uninstall is elevated.');
    Log('Inspect any remaining entry: ' + Client + ' mcp get winmon');
    Log('Remove only entries pointing to this installation; see the MCP migration guide for scoped removal commands.');
    if not UninstallSilent then begin
      Message := '{#McpCleanupSkipped}';
      StringChangeEx(Message, '{0}', Client, True);
      SuppressibleMsgBox(Message, mbInformation, MB_OK, IDOK);
    end;
    Exit;
  end;
  ResultCode := -1; Started := False;
  Executable := ExpandConstant('{app}\WinMon.Mcp.exe');
  Params := '--installer-registration ' + Client + ' --install-path "' + Executable + '" --unregister';
  try
    if Client = 'claude' then
      Started := ExecAndLogOutput(Executable, Params, ExpandConstant('{app}'), SW_SHOWNORMAL,
        ewWaitUntilTerminated, ResultCode, @ReadClaudeOutput)
    else
      Started := ExecAndLogOutput(Executable, Params, ExpandConstant('{app}'), SW_SHOWNORMAL,
        ewWaitUntilTerminated, ResultCode, nil);
  except
    Log('WinMon MCP registration cleanup raised an exception for ' + Client + ': ' + GetExceptionMessage);
  end;
  if not (Started and (ResultCode = 0)) then begin
    LogRegistrationFailure(Client, 'registration cleanup', Started, ResultCode);
    if Client = 'codex' then begin
      Log('Inspect any remaining entry: codex mcp get winmon');
      Log('Remove only a stale entry pointing to this installation: codex mcp remove winmon');
    end else begin
      Log('Run these commands in PowerShell.');
      Log('Inspect any remaining entry: ' + ClaudeCommand('mcp get winmon'));
      Log('Remove only a stale user entry pointing to this installation: ' + ClaudeCommand('mcp remove --scope user winmon'));
    end;
    if not UninstallSilent then begin
      Message := '{#McpCleanupSkipped}';
      StringChangeEx(Message, '{0}', Client, True);
      SuppressibleMsgBox(Message, mbInformation, MB_OK, IDOK);
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  if WizardIsTaskSelected('codex') then RegisterClient('codex');
  if WizardIsTaskSelected('claude') then RegisterClient('claude');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep <> usUninstall then Exit;
  UnregisterClient('codex');
  UnregisterClient('claude');
end;
