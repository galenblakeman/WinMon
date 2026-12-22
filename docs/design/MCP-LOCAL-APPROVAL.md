# Local approval for sensitive MCP tools

## Boundary

An MCP tool argument or description cannot prove that the person at the computer agreed to share sensitive data. The server must obtain an independent approval for each sensitive request before acquiring readings, opening files or starting collection. Approval is never cached.

The seven guarded requests are network endpoints, hardware identifiers, saved capture report text, saved incident bundle contents, incident bundle comparisons, a new incident recording and a background incident watch. Ordinary redacted queries and filename discovery remain available without a dialog. The prompt names the requested tool, uses localized WinMon text, defaults to No and fails closed without an interactive Windows desktop. A declined call returns `approvalRequired` with no data.

The MCP host injects the Windows prompt when it constructs `DiagnosticTools`; the default constructor behavior denies access. Tests inject an approval callback to exercise normal tool behavior and separately verify denial across all seven paths. The stdio test can set `WINMON_MCP_DISABLE_LOCAL_APPROVAL=1` to force denial without opening a dialog; this switch cannot grant approval. This protects the server boundary even when an agent sets a sensitive-data flag or follows instructions embedded in telemetry.

## Landed result

The guards are in `src/WinMon.Mcp/DiagnosticTools.cs` and its capture and incident tool files. `LocalMcpApproval.cs` owns the native prompt. The implementation follows this design; it does not introduce session-wide approval or change redacted tool output. Native dialog placement and interaction still need a manual desktop smoke check.
