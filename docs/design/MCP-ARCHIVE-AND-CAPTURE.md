# MCP archive review and bounded capture

## Goal

Give an agent enough saved evidence to review a chosen performance window without confusing archive recency with proof that the desktop is running. Let the user explicitly request a short incident recording when current evidence is needed.

## Design

- `get_recorder_status` reads the trend archive and reports retained bounds, last observed minute, archive write time, and CPU coverage in the preceding hour. A two-minute recency flag is evidence of recent saved data only.
- `get_resource_trend_summary` loads one trend snapshot for 1–16 metrics over one UTC-minute-aligned interval of 1–168 whole hours. Each metric keeps its own coverage, peak, and target-change flag. Missing time is not zero use.
- `get_detailed_history` reads an existing `history.bin` checkpoint without consuming it. A one-hour maximum query, observation pages, and at most five ranked processes per point bound the result. It does not make seven-day trends into seven-day process history.
- `record_incident` acquires the shared MCP sampler for at most 60 seconds and writes a new `.wmincident` file only at an explicit local path. It can require a threshold to hold for consecutive valid seconds. It does not change desktop rules or overwrite files. The bundle may retain process paths; the MCP response omits them.

All four tools use the existing diagnostic envelope, path validation, cancellation, single-reader slots for archives and capture, and response-size limit. Saved names are treated as untrusted data. The read tools do not start sampling.

## Landed

Implemented in `src/WinMon.Mcp/ResourceArchiveTools.cs`, `DetailedHistoryTools.cs`, and `IncidentCaptureTools.cs`. This differs from a persistent unattended watch: the capture tool is a bounded request. Long-duration trend collection remains the desktop recorder's responsibility.
