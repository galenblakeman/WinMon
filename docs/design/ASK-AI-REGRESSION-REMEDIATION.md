# Ask AI live regression remediation

## Goal

Remediate the WinMon 6.4.8 live Ask AI findings without adding hardware polling or coupling the desktop to the MCP transport. Exact history must correlate one retained observation, explicit live questions must ignore stale historical scope, process navigation must reveal its target, and the provider must receive only bounded desktop selection context.

## Capability matrix

| Capability | Ask AI | WinMon.Mcp | Shared implementation |
| --- | --- | --- | --- |
| Live system snapshot | Fresh CPU, physical memory, GPU identity, network rates and named primary/secondary disk activity and throughput | Structured `SystemMetrics`, including compatible primary fields and a per-disk list | Existing `MonitorSample` / `ResourceSample` |
| Detailed historical observations | `detailed_history`, exact half-open range, up to 10 observations per answer | `get_detailed_history`, paged up to 30 | `DetailedHistoryQuery` |
| Resource trends and peaks | Up to seven days, charts and process leads | Trend archives and summaries | `ResourceTrendArchive` |
| Process identity | PID and lifetime start/domain in exact history and desktop selection | `ProcessIdentity` | `ProcessLifetimeIdentity` |
| Per-disk telemetry | Named C:/D: active, read, write and combined rates; exact retained latency/queue data | Backward-compatible primary fields plus `Disks` | `ResourceSample` |
| Desktop selection and filters | Submission-time, privacy-bounded context | Not applicable; MCP has no desktop UI | Desktop-only `AiDesktopContext` |
| Services, startup, captures, incidents, events and recorder | Existing read skills | Existing MCP tools | Existing shared collectors/projections where applicable |

## Landed

- `MonCore.DetailedHistoryQuery` owns exact, bounded, half-open observation selection. MCP retains its public response while Ask AI formats the same retained samples with CPU, memory, GPU adapter, both disks, network and process lifetime identity.
- Same-observation follow-ups resolve from saved `AiLead.Time`, not reconstructed answer prose. Explicit offsets and `Z` disambiguate daylight-saving transitions; ambiguous local wall times continue to be rejected.
- Explicit current system questions discard inherited request context and deterministically collect a fresh `current_readings` snapshot. Review mode can use that minimal system snapshot without adding a top-process list.
- Current snapshots retain named primary and secondary disk active/read/write/combined rates and preserve zero separately from unavailable.
- Compound running-process plus system-memory/CPU questions deterministically compose process details with current system readings. JSON-only output remains the provider's response and regression coverage parses it with `System.Text.Json`.
- Desktop context is captured before provider work starts. It includes the active tab, actual selected process identity, search, relevant filters, grouping/ranking, live/history state and selected device names; it omits paths, command lines and endpoints.
- Process navigation uses exact PID search, individual mode and selection, relaxing App Only and Pinned Only only in the view needed to reveal a historical target. Saved live-view preferences remain intact for a historical jump.
- Chat history ownership, modal behavior, restoration, charts, token totals and scrolling were inspected and found already implemented. No behavior was changed solely for the external automation activation failure.

## Departures and limitations

- `ResourceSample` currently retains two selected physical disks, so Ask AI and MCP can expose those two without new polling. Arbitrary numbers of physical disks and structured volume-to-device mappings require a collector/data-model expansion.
- Exact desktop history reads the observations retained by the desktop session/checkpoint. Resource-only background observations remain identifiable and cannot provide process attribution.
- No live provider benchmark was run. Deterministic request tests prove that stale snapshots and unnecessary process rankings are absent from explicit current requests, but do not establish network latency or billed-token savings.
- Modal activation must be verified with native keyboard/mouse and UI Automation clients; source inspection cannot certify the behavior of the external automation tool used in the original run.

