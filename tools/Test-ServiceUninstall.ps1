#requires -Version 7.4
# Compile and exercise the real uninstaller options/dispatch/reporting against a fake app boundary.
# The harness exits in InitializeSetup before any installation; it never requests elevation or removes services.
[CmdletBinding()]
param(
    [string]$InnoCompiler = (Join-Path $PSScriptRoot '../artifacts/toolchain/innosetup-6.7.3/ISCC.exe'),
    [switch]$PreviewOptions
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$run = Join-Path $root "artifacts/service-uninstall/$([guid]::NewGuid().ToString('N'))"
$packaging = Join-Path $run 'packaging'
New-Item -ItemType Directory -Path $packaging, (Join-Path $run 'publish'), (Join-Path $run 'src/WinMon/Assets') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $run
Copy-Item -LiteralPath (Join-Path $root 'src/WinMon/Assets/WinMon.ico') -Destination (Join-Path $run 'src/WinMon/Assets')
foreach ($file in 'WinMon.exe', 'WinMon.Cli.exe', 'WinMon.Mcp.exe') {
    Set-Content (Join-Path $run "publish/$file") 'Compile-only fixture; never executed.'
}
$source = Get-Content (Join-Path $root 'packaging/WinMon.iss') -Raw
Copy-Item -LiteralPath (Join-Path $root 'packaging/VersionComparison.iss'), (Join-Path $root 'packaging/InstallDirectoryChecks.iss'), (Join-Path $root 'packaging/InstallGuards.iss') -Destination $packaging
$stubs = @'
var TestCleanupCode, TestCleanupCalls: Integer;
    TestCleanupStarts: Boolean;
    TestCleanupCommand, TestCleanupMessage: String;

function TestCleanupExec(const Filename, Params, WorkingDir: String; const ShowCmd: Integer;
  const Wait: TExecWait; var Code: Integer): Boolean;
begin
  if (ExtractFileName(Filename) <> 'WinMon.exe') or (ShowCmd <> SW_HIDE) or
    (Wait <> ewWaitUntilTerminated) then RaiseException('Incorrect cleanup invocation');
  if (Params <> '--uninstall-services') and (Params <> '--uninstall-services-and-history') then
    RaiseException('Unexpected cleanup command');
  TestCleanupCalls := TestCleanupCalls + 1; TestCleanupCommand := Params;
  Code := TestCleanupCode; Result := TestCleanupStarts;
end;

procedure TestCleanupLog(const Message: String);
begin
  TestCleanupMessage := Message;
end;
'@
$harness = $source.Replace('{app}', '{tmp}').Replace('[Code]', "[Code]`r`n$stubs").
    Replace('if not Exec(', 'if not TestCleanupExec(').
    Replace('Log(Message);', 'TestCleanupLog(Message);').
    Replace('if not UninstallSilent then MsgBox', 'if False then MsgBox')
$evidence = Join-Path $run 'passed.txt'
$checks = @'

procedure ResetCleanup(KeepServices, DeleteHistory: Boolean);
begin
  InitializeServiceUninstallOptions(KeepServices, DeleteHistory);
  TestCleanupCalls := 0; TestCleanupCode := 0; TestCleanupStarts := True;
  TestCleanupCommand := ''; TestCleanupMessage := '';
end;

function InitializeSetup: Boolean;
begin
#ifndef ServiceUninstallPreview
  if not HasUninstallOption('KEEPSERVICES') or not HasUninstallOption('DELETEBACKGROUNDHISTORY') then
    RaiseException('Uninstall parameter parsing failed');
#endif
  ResetCleanup(False, False);
  if not RemoveServicesOnUninstall or DeleteBackgroundHistoryOnUninstall then RaiseException('Incorrect defaults');
  RemoveInstalledServices; ReportServiceCleanup;
  if (TestCleanupCalls <> 1) or (TestCleanupCommand <> '--uninstall-services') or
    (ServiceCleanupFailures <> 0) or (TestCleanupMessage <> '') then RaiseException('Default cleanup failed');
  ResetCleanup(True, False); RemoveInstalledServices;
  if TestCleanupCalls <> 0 then RaiseException('Keep services launched cleanup');
  ResetCleanup(True, True); RemoveInstalledServices;
  if DeleteBackgroundHistoryOnUninstall or (TestCleanupCalls <> 0) then RaiseException('Keep services deleted history');
  ResetCleanup(False, True); RemoveInstalledServices;
  if (TestCleanupCalls <> 1) or (TestCleanupCommand <> '--uninstall-services-and-history') then
    RaiseException('Explicit history deletion was not forwarded');
  ResetCleanup(False, False); TestCleanupCode := 2; RemoveInstalledServices; ReportServiceCleanup;
  if (ServiceCleanupFailures <> 2) or (Pos(CustomMessage('InstallerServiceUninstallSensor'), TestCleanupMessage) = 0) or
    (Pos(CustomMessage('InstallerServiceUninstallNetwork'), TestCleanupMessage) > 0) then
    RaiseException('Partial failure report is incorrect');
  ResetCleanup(False, False); TestCleanupStarts := False; RemoveInstalledServices;
  if ServiceCleanupFailures <> 7 then RaiseException('Launch failure was not reported');
  ResetCleanup(False, False); TestCleanupCode := 1618; RemoveInstalledServices;
  if ServiceCleanupFailures <> 7 then RaiseException('Busy application was not reported');
  ResetCleanup(False, False); TestCleanupCode := 7; RemoveInstalledServices; ReportServiceCleanup;
  if (TestCleanupCalls <> 1) or (Pos(CustomMessage('InstallerServiceUninstallNetwork'), TestCleanupMessage) = 0) or
    (Pos(CustomMessage('InstallerServiceUninstallCollection'), TestCleanupMessage) = 0) then
    RaiseException('Cancelled cleanup report is incorrect');
  SaveStringToFile('__EVIDENCE__', 'Focused uninstall scenarios passed', False);
  __PREVIEW__
  Result := False; { Always exit before any real installation or uninstallation. }
end;
'@
$preview = if ($PreviewOptions) { 'ResetCleanup(False, False); SelectServiceUninstallOptions;' } else { '' }
$harness += $checks.Replace('__EVIDENCE__', $evidence.Replace("'", "''")).Replace('__PREVIEW__', $preview)
$script = Join-Path $packaging 'WinMon.iss'
Set-Content $script $harness -Encoding utf8NoBOM
$compilerArguments = @('/DAppVersion=6.1.0', "/DPublishDirectory=$run/publish", '/DDesktopDirectoryConflict=Conflict',
    '/DDowngradeBlocked=Downgrade', "/DReleaseDirectory=$run/output", '/DNetworkServiceSetup=1', '/DNetworkServiceTask=Process traffic: Monitor network traffic by process', '/DServicesNote=Selected monitoring features require administrator approval to install.', '/DSensorServiceSetup=0')
if ($PreviewOptions) { $compilerArguments += '/DServiceUninstallPreview=1' }
& $InnoCompiler @compilerArguments $script > (Join-Path $run 'compile.log')
if ($LASTEXITCODE -ne 0) { throw "Uninstall harness compilation failed. See $run/compile.log" }
$executable = Join-Path $run 'output/WinMon-6.1.0-Setup-x64.exe'
if ($PreviewOptions) { Write-Host "Preview harness (no installation): $executable"; return }
$process = Start-Process -FilePath $executable -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', `
    '/KEEPSERVICES', '/DELETEBACKGROUNDHISTORY', "/LOG=`"$run/harness.log`"" -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(30000)) { $process.Kill(); throw 'Uninstall harness timed out.' }
if (!(Test-Path -LiteralPath $evidence)) { throw "Uninstall scenarios failed. See $run/harness.log" }
Write-Host "PASS focused uninstall options, dispatch and reporting: $run"
