const FileAttributeReparsePoint = $400;
const InvalidFileAttributes = $FFFFFFFF;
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
