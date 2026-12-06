# MCP incident investigations

## Goal

Let an agent inspect disk attribution already saved by the desktop, compare two saved incidents, and capture a targeted future event without keeping a tool call open for the full watch.

## Design

- `read_incident_bundle` projects the saved disk trace's status, coverage and bounded process totals. It returns no trace when the file has none. Process names use the same sanitization as other incident output; the response budget trims trace rows before timeline pages.
- `compare_incident_bundles` reads two explicit local files and uses a common resource metric. It reports each file's observed average, peak, gaps and adjacent windows around its saved selection. Deltas are second minus first. It does not equate process identities from separate recordings.
- `record_incident` accepts targeted process, app and service rules, up to 300 seconds of untriggered capture or a 3600-second threshold deadline. It retains a short lead-in while waiting and stops after at most 15 seconds of follow-up. Saved observations include available process traffic, with endpoint flows removed.
- `start_incident_watch` observes one rule in the background while this MCP server session remains open. It uses the shared sampler, saves only new files under an explicit local folder, and stops after a bounded time or count. Its status and stop tools expose no folder path. It requires no CLI or desktop process. It does not survive the MCP server process ending.
- `Program.cs` registers the tool methods against one explicitly constructed `DiagnosticTools` instance. The installed ModelContextProtocol 2.4.0 `WithTools<DiagnosticTools>()` form creates a tool instance for each invocation, which would lose watcher state between start, status and stop calls.

## Landed

Implemented in `src/WinMon.Mcp/IncidentTools.cs`, `IncidentComparisonTools.cs`, `IncidentCaptureTools.cs` and `IncidentWatchTools.cs`. Unlike the CLI watcher, the MCP watcher has a one-hour maximum and saves up to 20 incidents without deleting old files. A canceled post-trigger capture is dropped rather than saved partially.
