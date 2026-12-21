{ Shared wizard guards. Before including, define UninstallKey (this installer's own uninstall key) and
  DirectoryConflict, include VersionComparison.iss and declare HasConflictingDirectory. }
function IsDowngrade: Boolean;
var Existing: String;
begin
  Result := False;
  if not RegQueryStringValue(HKCU, '{#UninstallKey}', 'DisplayVersion', Existing) then Exit;
  Result := IsOlderVersion('{#AppVersion}', Existing);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := (CurPageID <> wpSelectDir) or not HasConflictingDirectory(WizardDirValue);
  if not Result then SuppressibleMsgBox('{#DirectoryConflict}', mbError, MB_OK, IDOK);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if HasConflictingDirectory(WizardDirValue) then Result := '{#DirectoryConflict}';
  if (Result = '') and IsDowngrade then Result := '{#DowngradeBlocked}';
end;

{ Returns Value without the semicolon-separated entries equal to Entry, ignoring case and surrounding spaces. }
function RemovePathEntry(const Value, Entry: String): String;
var Item, Remaining: String; Separator: Integer; First, Last: Boolean;
begin
  Remaining := Value; Result := ''; First := True;
  repeat
    Separator := Pos(';', Remaining);
    if Separator = 0 then begin Item := Remaining; Remaining := ''; Last := True; end
    else begin Item := Copy(Remaining, 1, Separator - 1); Delete(Remaining, 1, Separator); Last := False; end;
    if CompareText(Trim(Item), Entry) <> 0 then begin
      if not First then Result := Result + ';';
      Result := Result + Item; First := False;
    end;
  until Last;
end;
