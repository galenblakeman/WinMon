function NextVersionPart(var Value: String): Integer;
var Separator: Integer; Part: String;
begin
  Separator := Pos('.', Value);
  if Separator = 0 then begin Part := Value; Value := ''; end
  else begin Part := Copy(Value, 1, Separator - 1); Delete(Value, 1, Separator); end;
  Result := StrToIntDef(Part, -1);
end;

function IsOlderVersion(Candidate, Existing: String): Boolean;
var Index, OldPart, NewPart: Integer;
begin
  Result := False;
  for Index := 1 to 3 do begin
    OldPart := NextVersionPart(Existing); NewPart := NextVersionPart(Candidate);
    if (OldPart < 0) or (NewPart < 0) then Exit;
    if NewPart < OldPart then begin Result := True; Exit; end;
    if NewPart > OldPart then Exit;
  end;
end;
