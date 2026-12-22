# MCP live test fixes

Black-box testing of WinMon.Mcp 6.4.8 on December 22, 2026 found responses that were wrong or hard to act on. All changes keep schema version 1.

## What landed

- **GPU selection.** Automatic selection took the busiest engine of any adapter, so a sample without valid readings for the hardware GPU could select Microsoft Basic Render Driver. `WindowsGpuSampler` now skips adapters DXGI marks as software when hardware exists. It keeps the selected adapter, with an unavailable load, for up to two missed samples. Desktop, CLI, MCP and background collection share the sampler.
- **Background app traffic.** `recordingIssue` reports a missing collector, a missing network service, or a network service older than 6.4.8. Older services refuse the collector's account, and the collector then retries without saving a file.
- **Start times.** `startedAtUtc` is derived from the start token when its domain is Windows file time. Other domains stay null unless the collector supplies a time.
- **UTC.** One JSON converter writes every timestamp in UTC.
- **Parallel calls.** Short reads wait up to ten seconds for their slot. Each slot still admits one reader, so memory use is unchanged. `busy` carries `retryAfterSeconds`.
- **Specific reasons.** `record_incident` returns `fileExists`. `read_capture_report` puts the reason in `collectionError`. Neither includes a path.
- **Event coverage.** MCP recordings do not read Windows event logs. `read_incident_bundle` reports `NotCollected` instead of `Unknown`. The saved format is unchanged, so the value is inferred when reading and also covers version 1 files.
- **Traffic warm-up.** The first `get_process_network_traffic` response carries `retryAfterSeconds` and `warmingUp`.

## Limits

- `recordingIssue` checks installed files and versions. It does not detect a stopped service or a refused connection for another reason.
- Ask AI's past-traffic answer does not show the recording issue.
