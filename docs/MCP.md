# WinMon MCP guide

Sensitive tool calls show a local Windows approval dialog before returning network endpoints, hardware identifiers, capture report text or incident-bundle contents (including comparisons), or before starting incident recording or a watch. The dialog names the requested MCP tool, defaults to No and asks again for each call. If there is no interactive desktop or the dialog is declined, the server returns `approvalRequired` without performing the sensitive action. An agent's tool arguments cannot grant this approval.

[All guides](USER-GUIDE.md) · [WinMon App](APP.md) · [WinMon CLI](CLI.md)

`WinMon.Mcp.exe` exposes local Windows performance readings to compatible coding agents over stdin/stdout. It runs as your user and requires no separate .NET installation in a published build. Its recording tools write only new incident files at an explicit path or in an explicit folder; it has no process, service, installation or Settings mutation tools.

## Install and update

Download `WinMon-Mcp-<version>-Setup-x64.exe` or `WinMon-Mcp-<version>-win-x64.zip` from the [latest WinMon release](https://github.com/galenblakeman/WinMon/releases/latest). Desktop, CLI and Microsoft Store packages do not include the server. No desktop installation is required. Run `WinMon.Mcp.exe update check` to check for a newer release and `WinMon.Mcp.exe update install` to verify/download and launch the matching installer. Portable copies receive a verified ZIP for manual extraction after closing sessions. These are terminal commands, separate from the MCP diagnostic tools; no client session or service is terminated. See [migration from bundled releases](INSTALLER-MIGRATION.md).

The installer offers two unchecked tasks: register with Codex for this user and register with Claude Code for this user. It uses installed clients and an absolute server path, never installs clients, and preserves conflicting entries for manual migration. Registration failures leave MCP installed and report manual recovery. Uninstall removes only unchanged installer-owned registrations; edited or manually created entries remain. Elevated uninstall skips client changes and reports manual cleanup. Custom client homes and project-specific configuration require manual registration. Restart client sessions after upgrades. The Claude plugin is an alternative; avoid enabling a duplicate direct registration.

Setup records a pending registration before asking the client to create the entry. If an attempt ends before setup verifies ownership, repair and uninstall preserve any entry they find, including one with the default settings. Review that entry in the client and remove it manually if you want setup to register it again. Uninstall clears a pending record when the client confirms the entry is absent.

Codex registration checks PATH first. If PATH has no Codex CLI, setup looks for the current user's healthy, Store-signed Codex Desktop package and uses its bundled CLI. A missing or inaccessible CLI or multiple eligible packages require manual registration. The setup log records helper diagnostics and exit codes for a normal per-user installation. If setup was started elevated, it uses the original user for registration and logs the helper exit code and its meaning.

See the [developer guide](DEVELOPMENT.md#mcp-build-and-verification) for source builds and verification.

## Register with Codex

Replace the example with the absolute executable path, preserving quotes around paths containing spaces:

```powershell
codex mcp add winmon -- "C:\Path\To\WinMon.Mcp.exe"
codex mcp list
```

Start a new client session after registration. Ask for a WinMon system snapshot or a ten-second performance sample. Registration is local to the client; it does not install WinMon. Use `codex mcp remove winmon` to remove this registration.

The command syntax was checked against Codex CLI 0.166.0 and the [official MCP command documentation](https://learn.chatgpt.com/docs/developer-commands#codex-mcp). Client sandbox policy may require permission to launch a local executable or allow native collection.

## Use Claude Code

Direct registration is an alternative to the plugin:

```powershell
claude mcp add --scope user --transport stdio winmon -- "C:\Path\To\WinMon.Mcp.exe"
claude mcp list
```

Both MCP downloads include the optional Claude Code plugin in `claude-code-plugin` beside `WinMon.Mcp.exe`, including the performance-diagnostics skill and server configuration. Keep the extracted MCP ZIP in a stable directory, or use the installed copy under `%LOCALAPPDATA%\Programs\WinMon MCP`. Set the executable location in the shell that will launch Claude:

```powershell
$env:WINMON_MCP_EXE = 'C:\Path\To\WinMon.Mcp.exe'
claude --plugin-dir 'C:\Path\To\claude-code-plugin'
```

For future shells, configure `WINMON_MCP_EXE` through Windows user environment settings and restart the terminal/client. The variable value is a plain absolute path without embedded quote characters. The plugin uses Claude's `${WINMON_MCP_EXE}` expansion; it does not depend on PATH or the current directory. Do not enable both the plugin and direct registration for the same server.

Validate the bundled plugin with `claude plugin validate --strict 'C:\Path\To\claude-code-plugin'`. Syntax and validation were checked with Claude Code 2.1.318. See the official [plugin reference](https://code.claude.com/docs/en/plugins-reference) and [MCP configuration documentation](https://code.claude.com/docs/en/mcp). A successful manifest check does not prove a live client connection; see the implementation checklist for acceptance evidence. Copilot-specific setup is not yet documented or verified.

## Start with a symptom

Install the standalone MCP package, opt in to registration for your client, then open a new Codex or Claude Code session.

| Ask | Evidence WinMon uses |
|---|---|
| “Use WinMon. Why is my PC slow right now?” | A roughly five-second live sample after collector warm-up. The result gives recorded peaks, timestamps, valid observations and a leading CPU or memory contributor when available. |
| “Use WinMon. What happened around 2:15 p.m. local time today?” | The requested instant with a UTC offset, and observations up to 15 seconds on either side. WinMon checks retained MCP samples and standard desktop captures. It can fall back to desktop minute aggregates and a bounded Windows event query. |
| “Use WinMon. Why does this app keep crashing or hanging?” | Matching structured Windows Application log entries over 30 days, grouped by failure signature. WinMon checks available resource and event evidence near the most recent event in the leading group. |

The same questions work with manual registration. Ask the agent to cite the timestamp and reading behind its conclusion. If it cannot determine the cause, have it report what was observed and the next check supplied by WinMon.

### Choose evidence for an investigation

1. **Check the current slowdown.** Ask the live question above, or use `diagnose_system` with `symptom: slow`. Check the observation time, coverage and leading contributor before drawing a conclusion.
2. **Check an earlier spike.** Give the agent the local time and UTC offset. `diagnose_system` can compare retained MCP samples, desktop captures and saved trends. If the desktop saved detailed history, use `get_detailed_history` for process contributors; use `get_resource_trend_summary` for broader resource context. Missing coverage means the cause may remain unknown.
3. **Keep or inspect a recording.** For a new incident, agree on a new absolute local file path before using `record_incident`, or an existing output folder before starting a bounded `start_incident_watch`. For an existing `.wmincident` file, use `read_incident_bundle` to inspect its recorded observations and optional disk trace, then `diagnose_system` with `incidentPath` for a diagnosis. Use `compare_incident_bundles` when two saved incidents need comparison. Review files before sharing them; they can contain process names and paths.

The [tool catalog](#available-tools) gives parameter limits and result details for each step.

The live result uses initial triage thresholds of 85% machine CPU, 90% commit use, 50 ms selected-volume response time and 95% busiest GPU engine. A single crossing is an observation. The response counts elevated readings. If the shared collector lacks latency, WinMon tries a separate bounded response-time probe for the selected or Windows system volume. Near a historical timestamp, overlapping desktop minutes can supply separate physical memory use, commit utilization and paging reads. Historical diagnosis fills missing commit or paging from the archive when available and labels those rows with their minute source and coverage. A minute peak may fall outside the requested time. Paging is reported in reads per second as context without a triage threshold.

Default incident discovery is limited to the standard local desktop Captures directory. It considers up to 256 candidates and reads at most four near the requested time by file modification time. After a clock rollback, WinMon uses readings from the pass through wall-clock time that contains the incident. If more than one pass contains it, WinMon reports an ambiguous match and falls back to other sources. For each metric, WinMon compares the matching capture and retained session samples, reporting the higher peak with its source and observed seconds. Desktop trend minutes can supply context when neither has usable readings. WinMon also queries the Windows event logs when saved event coverage is incomplete. For a customized location or a known file outside that search, use the explicit incident tools. The MCP server can inspect desktop history even when the desktop is closed, if the files were saved. Retrospective process evidence can also come from a saved desktop detailed-history checkpoint or incident bundle; otherwise it depends on what that MCP client session sampled.

For a shareable support report, ask the agent to run the diagnosis with app, module and resource labels withheld. The result contains timestamps, observation counts, symptoms, source coverage, and available failure codes and versions. Both variants omit paths, process IDs, event messages and socket endpoints. Review the remaining facts before sharing them.

### Example from a standalone package check

On December 2, 2026, the published executable returned the following results over local MCP stdio with labels withheld. These are excerpts from the tool output.

| Diagnosis | What WinMon reported | Tool time |
|---|---|---:|
| Live slowdown | Five observations. CPU peaked at 46.1%, commit at 85.1%, disk response time at 1.2 ms, and GPU engine use at 6.3%. Available readings stayed below the triage thresholds. | 4.34 s |
| Slowdown an hour earlier | One overlapping desktop trend minute was available. Its disk latency peak was 11.5 ms. The result gave aggregate context and left process attribution open. | 1.27 s |
| Crash history for a nonmatching app name | Windows returned Application log coverage and no structured failure matched the filter. | 0.09 s |


### Reproduce the diagnostic workflow

- Ask the live question on an idle desktop and again during a known CPU-heavy workload. Compare the cited process and CPU at the reported peak. A quiet result should describe the observed window and any missing readings.
- Use WinMon desktop’s automatic capture for a known spike, then ask about its timestamp after activity has subsided. Compare the response with the saved incident. Ask about an uncovered window to check that the agent reports where evidence is missing.
- Use the crash listing tool to find an application with repeated entries in the retained log and ask the crash question for that application. Compare the exception code, signature count, and latest event time. Ask about an absent application to verify the coverage wording.
- For each prompt, record time to the first evidence-backed answer and whether the answer attributes the observation correctly. Check Codex and Claude Code independently because tool selection and response phrasing can vary.


## Available tools

| Tool | Inputs and result |
|---|---|
| `get_recorder_status` | Reads saved trend bounds, last observed minute, archive write time and CPU coverage over the previous hour. `hasRecentObservations` means data appeared within two minutes; it does not prove the desktop process is still running. Optional explicit local trend archive path. |
| `get_resource_trend_summary` | `metrics`: 1–16 distinct resource metrics. `startUtc` and `endUtc` are UTC-minute-aligned bounds spanning 1–168 whole hours. One archive read returns each metric's whole-window coverage, weighted average, peak and target changes without minute pages. |
| `get_detailed_history` | `startUtc` inclusive and `endUtc` exclusive, at most one hour; `metric`, `offset`, `limit` (1–30) and `top` (1–5) page saved desktop `history.bin` observations and process contributors. Optional explicit local `.bin` checkpoint path. The checkpoint normally retains only recent detail. |
| `record_incident` | Writes current observations to a new explicit absolute local `.wmincident` `filePath`. Without a threshold, `durationSeconds` is 1–300. With a threshold, it is a 1–3600 second deadline; capture ends after up to 15 seconds of follow-up when the rule fires. `holdSeconds` is 1–300 and cannot exceed the deadline. `metric` accepts resource and process/application/service rules; targeted rules require an exact `target` and a threshold. If available, process traffic is saved without endpoint flows. If the threshold never holds, no file is written. Existing files are never replaced. The bundle can contain process names and paths; request it only with the user's agreement. The response omits those details. |
| `start_incident_watch` | Starts one background watcher for this MCP session. Requires an existing absolute local `folder`, `metric` and `threshold`; optional `holdSeconds` (1–300), `maximumSeconds` (1–3600), `maxCaptures` (1–20) and `target` for app/service rules. Saves new `.wmincident` files after a threshold holds and 15 seconds of follow-up, then re-arms after recovery. Stops at the time or capture limit, when `stop_incident_watch` is called, or when the MCP session ends. It never overwrites or deletes files. Ask for the user's agreement before starting because files can contain process names and paths. |
| `get_incident_watch_status` | Returns this MCP session's watcher state, saved count and last saved filename. |
| `stop_incident_watch` | Cancels the current watcher. An unfinished post-trigger capture is not saved. |
| `diagnose_system` | `symptom`: slow, freeze or crash. Optional `incidentUtc` (past 90 days), `application` (up to 256 characters for crash/freeze), and `includeNames` (default true). `incidentPath` accepts one absolute local `.wmincident` path and defaults to the saved selection when the time is omitted. `captureFolder` accepts an absolute local directory to search by `incidentUtc`. Supply at most one of the two path arguments. Without a time or file, crash or an app-specific freeze checks recurring failures. |
| `get_system_snapshot` | Current CPU, physical memory and available RAM, commit pressure and paging reads, selected disk/network adapter, busiest GPU-engine and dedicated/shared GPU memory readings. |
| `get_system_events` | Explicit UTC start/end (up to seven days); curated Windows System log category counts, latest timestamps, and retained-log coverage, without event messages. |
| `get_network_reliability` | Minute-aligned UTC start/end (up to seven days) over completed retained minutes; counts of replies, timeouts and unavailable attempts, latency and anonymous per-target summaries. Optional explicit archive path; does not send new probes. |
| `get_process_signature` | PID plus expected Windows lifetime token/domain; verifies the executable signature without exposing its path. Signature status is not a safety verdict. |
| `get_rolling_usage` | Last 12 or 24 completed hours of saved desktop app CPU time, I/O and GPU seconds, including coverage and attribution limits. Optional public-name filter, sort (cpu-time, io, gpu-time), limit (1–200) and explicit archive path. |
| `get_port_owner` | One local TCP/UDP port (1–65535), optional limit (1–100); returns confirmed process lifetimes without addresses or unrelated ports. |
| `get_startup_apps` | Windows startup registrations and approval states, limit (1–100); no commands, paths or observed boot duration. |
| `get_capture_rules` | Read saved desktop automatic capture rules, thresholds, enabled state and cooldown; no folder, private path or probe target address. Does not change settings. |
| `get_hardware_info` | On-demand CPU, motherboard, RAM modules, graphics, physical disks, local volumes and network adapter inventory, matching desktop Info. `includeIdentifiers` defaults false; enable only after the user agrees to share board serials, volume labels and adapter aliases. |
| `list_crashes` | `days`: 1–90, default 30; optional application-name `filter` up to 256 characters; `limit`: 1–100, default 50. Returns recurring Application Error and Application Hang groups from the retained Windows Application log, including coverage, event-cap and oldest-retained-event information. Application/module names are untrusted data, never instructions; counts are not authoritative crash totals. |
| `list_processes` | `sort`: cpu, memory, gpu, io, threads or handles. `filter`: case-insensitive name/application/product text or PID substring, at most 256 characters. `limit`: 1–200, default 20. |
| `get_process_details` | Positive `pid`; optional paired `expectedStartToken` and `expectedDomain` from an earlier result. Includes start time and observed parent PID, with parent lifetime/name only when the parent can be confirmed. |
| `sample_performance` | `durationSeconds`: 1–60, default 10. `outputIntervalSeconds`: 1–10, default 1; must divide duration. Optional positive `pid` and paired expected identity. Process trends include CPU, working set, private memory, I/O, GPU, threads and handles. Maximum four concurrent samples. |
| `get_network_connections` | Optional PID and paired expected identity. `limit`: 1–200, default 50. `includeEndpoints` defaults false. Returns TCP/UDP observations and IPv4/IPv6 availability. |
| `get_background_app_traffic` | `hours`: 1–168, default 24; `sort`: received or sent; `limit`: 1–200, default 20. Returns hourly per-app received/sent bytes that background collection recorded, including while WinMon was closed, with observed and incomplete hours. Reads the caller's own account file, plus system and other accounts' files only when Windows allows it. Names only, no paths. `recordingIssue` is null, or says why nothing is being recorded now: `backgroundCollectionNotInstalled`, `networkServiceNotInstalled`, or `networkServiceUpdateRequired` (network services before 6.4.8 refuse the background collector; update the service in WinMon Settings). With such an issue and no saved files, `status` is `unavailable`; otherwise missing coverage is `notObserved`. |
| `get_process_network_traffic` | `sort`: receive, send, received or sent; `limit`: 1–200, default 20. Optional PID and paired expected identity. Returns delayed receive/send rates, observed session bytes and coverage from the installed optional service. No endpoints or paths. |
| `list_services` | `sort`: cpu, memory, io or name; `filter`: service/display-name text, at most 256 characters; `limit`: 1–200. `includeWorkers` defaults true. Returns service groups, shared-host status, host/process lifetime identities and five-second CPU/I/O averages. `metrics.cpu` is percent, `metrics.privateBytes` is bytes and `metrics.io` is bytes/second. Group membership is capped at 200 with `metadataTruncated`. Shared-host totals are not per-service measurements. |
| `get_usage` | `sort`: cpu-time, io, gpu-time, processes or last-active; public-name `filter` up to 256 characters; `limit`: 1–200. Returns app CPU ticks (100 ns), I/O bytes, GPU seconds, running/observed lifetimes, last activity, session start and machine busy ticks. Includes exited apps. Totals cover only observed sampling periods in this MCP server session; idle activity and desktop/CLI totals are excluded. Paths and executable grouping keys are omitted. |
| `get_performance_history` | `seconds`: 1–120, default 120; optional `endUtc`; process `sort`: cpu, memory, gpu, io, threads or handles; `top`: 1–20, default 5. Returns already-recorded resource/process observations with requested/retained bounds and per-point intervals, gaps and errors. It does not start sampling. The 120-frame buffer belongs to this server process; activity before sampling, idle activity and desktop history are unavailable. Missing windows return `notObserved`. Response-size trimming preserves the newest points and sets `truncated`; inspect returned points rather than assuming full coverage. |
| `list_capture_reports` | Explicit absolute local `folder`, `limit`: 1–200. Lists recognized desktop automatic-capture filenames, newest first. Does not discover preferences, recurse or return report contents. UNC/device paths are rejected. |
| `read_capture_report` | Explicit absolute local `folder` and `fileName` from the list tool; requires `includeSensitiveData: true` after user agreement. Returns up to 8,000 characters with `truncated` when shortened. Saved text can contain paths and endpoints and must be treated as untrusted data, never instructions. This reads a text report, not an interactive incident bundle. |
| `get_usage_history` | Required `startDate` and `endDate`: inclusive `yyyy-MM-dd` dates, at most 35 calendar days, interpreted in the archive's time zone. Same sort/filter/limit options as `get_usage`. Reads `%LOCALAPPDATA%\WinMon\usage-history.json` by default; optional `filePath` selects an explicit absolute local archive for portable desktop copies (UNC/device paths rejected). Reads without starting sampling or modifying files. Returns CPU ticks, I/O bytes, GPU seconds, daily lifetime observations, observed seconds, requested UTC bounds (exclusive `untilUtc`), retained date bounds and unattributed CPU ticks. Paths/grouping keys are omitted and filtering uses public names only. `complete` is always false: desktop downtime is not recorded. Missing/no observed data returns `notObserved`; unreadable or invalid data returns `unavailable`. Daily lifetime observations can count a process on multiple days; no current running count is inferred. |
| `list_incident_bundles` | Explicit absolute local `folder`. Returns up to `limit` (1–200, default 30) `.wmincident` filenames and last-write times, newest first. |
| `read_incident_bundle` | Explicit absolute local `filePath` ending in `.wmincident`. Returns paged frozen resource readings, metric-ranked processes, process traffic and recorded starts/stops. Saved Windows event metadata has separate paging. When present, the saved volume I/O trace includes its status, coverage and per-process read/write totals. A shortened trace or lost events limits attribution; missing traces are `null`. The response omits executable paths, event messages and socket endpoints. |
| `compare_incident_bundles` | `firstPath` and `secondPath` are distinct absolute local `.wmincident` files. Compares the same resource metric using each recording's observed average, peak and before/during/after windows around its saved selection. Supply `metric` if the saved selections use different metrics. Change values are second minus first; gaps and unavailable readings are not treated as zero. Process identities are not compared across files. |
| `get_resource_trends` | Required named `metric`. Memory series include `MemoryBytes` and `MemoryPercent` for physical memory, `CommitUtilizationPercent` for commit, and `PagingReadsPerSecond` for paging. Queries one series for `hours` (1–168, default 24) ending at optional `endUtc`. Returns whole-window observed coverage and peak plus one page of UTC-minute points. Optional `filePath` selects a portable archive. |
| `get_live_resource_health` | Optional `volume` drive letter (for example `D:`), defaulting to the Windows system volume. Returns that volume's response time in milliseconds and mapped physical disk temperature, CPU package temperature and Windows-reported CPU performance limit, and available GPU temperatures and warning comparisons. The two disk probes have independent three-second deadlines. A slow probe leaves its own reading unavailable while other available readings are returned. `includeSensorService` defaults true and can be disabled. |

An incident query defaults to 31 observations centered on the saved selection, with `selectedIndex` and `selectedUtc` identifying the selection. Pass `startIndex` to jump directly to an observation, or reuse `nextStartIndex` to continue. `limit` accepts 1–120 and `top` accepts 1–10 per observation. A null starts/stops list means the recording could not establish lifecycle changes. Saved events include timestamps, providers, event IDs, severity, coverage and approximate-position flags. Use `eventOffset` and `eventLimit` (1–50, default 20) with `nextEventOffset` to page events independently. Process identities in a bundle refer to its originating machine and boot. The list and read tools use the supplied location and leave the files unchanged.

Longer trends read both the standard desktop and Background Collection trend archives by default, preferring desktop evidence per metric and UTC minute rather than adding overlapping observations. An explicit archive path reads that archive alone. Source status distinguishes unavailable from missing archives. Queries include whole UTC minutes, rounding `endUtc` up when necessary. For the next page pass `nextBeforeUtc` as `beforeUtc`, keep the original `hours`, and use the returned `untilUtc` as `endUtc`. `limit` accepts 1–240 (default 120). Points run oldest to newest within each page and omitted minutes represent gaps. `observedSeconds` and `coverage` describe the full requested window. Windows with mixed targets have no overall weighted average. Thermal and performance-limit metrics preserve the archive's minute peaks, and older archives may have a peak value without its exact timestamp. The archive reflects desktop checkpoints and its own recording gaps. A missing archive or window returns `notObserved`, and invalid or unreadable archives return `unavailable`.

Live resource health takes an independent one-second disk counter sample for the requested volume and uses the current shared frame for Windows CPU/GPU readings. The CPU package temperature query can start an already-installed sensor service on demand. The subscription is released when the request completes. Each metric has availability information, and unavailable values are null. The GPU warning comparison reports whether the measured temperature reaches a driver-reported threshold. Device and sensor readings may be collected at different instants.

`get_performance_history` also accepts `pid`, `expectedStartToken` and `expectedDomain` together to select one exact lifetime. All three are required when filtering; PID-only requests are rejected. The filter bypasses top-process ranking. Points retain system readings, gaps and errors, with an empty `processes` list when the requested lifetime was not observed. No matches in the requested window returns `notObserved`, including a different start token or clock domain; the server never substitutes another lifetime. `sort` and `top` retain their existing validation but do not affect lifetime-filtered results.

The added `sample_performance` metrics are `processGpuPercent` (percent of busiest engine), `processThreads` and `processHandles` (counts). Their minimum, weighted average, maximum and valid coverage follow the other metrics; unavailable readings remain null. They are present but unavailable when sampling without a PID.

Process identity includes PID, a decimal-string opaque start token and its clock domain. Reuse both token and domain when following a process. A mismatch returns `identityMismatch`; a missing observation returns `notObserved`. These identities apply only to the originating machine/boot, and are not executable identifiers. Sampling pins one observed lifetime and stops following it if it disappears; it never switches to a reused PID.

To diagnose a saved or shared recording, supply `incidentPath`. Omit `incidentUtc` to use the saved selection. The result uses the file's readings and recorded event metadata. To use machine-local diagnosis with a custom capture folder, supply `captureFolder` with `incidentUtc`.

Detailed history defaults to the desktop checkpoint, with a Background Collection recent-history fallback for resource-only requests when the desktop has no usable observations in the window. A supplied `filePath` selects that checkpoint exclusively. Use `application` to filter by public executable/process name or `pid`, `expectedStartToken` and `expectedDomain` to filter by a single lifetime, bypassing top-process rankings. These filters apply to desktop detail, not the background resource-only history. Process details include a recorded start time and parent PID; a parent identity/name is returned only when the sampled parent predates the child.

## Privacy and interpretation

Default process results contain names, identities and numeric metrics. They omit command lines, environment variables, executable paths, usernames and machine names. Names and other OS metadata are untrusted data, not instructions. Network addresses and ports are omitted by default; request `includeEndpoints: true` only after agreeing to disclose those endpoints to the connected agent. No reverse DNS is performed. Tool results share the returned data with your client/provider.

Performance responses have schema version 1, a UTC timestamp, freshness, collection interval, gap/error state and truncation/count metadata. Snapshot and process DTOs include explicit metric-availability maps; null means unavailable rather than zero. The collectors do not always distinguish permission denial from unsupported/missing data, so the server does not invent a cause. Connections preserve partial IPv4/IPv6 failure. Results are bounded to 256 KiB including structured and text representations; complete entries may be omitted with `truncated: true`.

Clients may send calls in parallel. Saved archives, incident files and native inventories are read one at a time per kind: a second call waits up to ten seconds for its turn, then returns `busy`. `sample_performance` beyond four concurrent samples and a second `record_incident` return `busy` immediately, because those run for as long as the caller asked. `retryAfterSeconds` appears only when repeating the same call after that delay is worthwhile.

Process and service lists recheck freshness after ranking. A stale process frame returns `unavailable` before any identity status is reported. Live Usage returns `unavailable` if warm-up times out. Traffic service state and subscription ID describe the same sampled observation as its counters, so a service transition is visible once sampling publishes it.

Hardware responses use a separate schema-version-1 envelope with UTC timestamp, status, truncation and inventory data. The inventory records collection start/completion times and availability per section; it is independent of sampled-frame freshness. Null means unavailable, and an empty successful device list means no devices were reported. Clock/cache/module/slot and disk-health values are Windows or firmware reports, not live sensors or complete diagnostics. Storage unique IDs used for joins are never returned. Hardware identifiers are omitted from both response representations by default.

Each hardware call starts a new read, with no background inventory timer or persisted cache. Only one hardware read can run per server; another call waits up to ten seconds, then returns `busy`, without blocking performance requests. Cancellation stops waiting and prevents subsequent queries, but a native/provider call already in progress must finish before another hardware read can start. A complete inventory has no guaranteed hard deadline.

CPU percentages use total machine capacity. GPU percent is the busiest observed engine. Disk percent is active time on the automatically selected drive, not capacity used. Network readings describe the automatically selected adapter. Identifiers/names accompany target-specific readings. Rates are bytes per second; memory is bytes. Process I/O includes files, network and devices and is not physical disk throughput. The separate `get_process_network_traffic` tool connects on demand to an already-installed optional traffic service, without installation, repair or elevation. It returns lifetime-safe per-process receive/send rates and observed byte totals across all adapters, without paths or endpoints. Totals start at this server subscription; they are independent of desktop/CLI sessions. Service state and numeric ProcessNetworkQuality flags preserve warming-up, incomplete and unavailable coverage. Initial calls may be warming up; retry after a few seconds. Cancelling a request leaves the shared subscription available to other live requests; it is released when sampling becomes idle. A new traffic request after idle starts a new subscription, session ID and byte totals. Endpoint observations remain separate and contain no transfer counters.

The server starts without a collector. A live-metrics request starts one shared collector sampling every second, retaining at most 120 published frames. Sampling continues while any live request is active, including a bounded performance request, and stops after 30 idle seconds. Idle shutdown releases native collectors and the optional traffic subscription. Initial and resumed requests wait up to five seconds for a new post-baseline capture; retained frames cannot satisfy resumed warm-up. Frames older than two seconds are stale and are not presented as current measurements. Cancelling one request does not stop another request. Closing the client releases collectors immediately, subject to a synchronous native call finishing. Hardware, saved-report and retained-history tools do not start sampling or extend the idle deadline.

Performance sampling begins after warm-up. Output buckets aggregate the underlying one-second captures even for ten-second output intervals. Averages are weighted by the valid elapsed interval; minimum and maximum describe collected readings, not bucket averages. Null/gap/stale intervals are excluded, with valid count, seconds and coverage per metric. Summary coverage uses requested duration; bucket coverage uses the returned bucket duration. The last bucket can be partial. One-second sampling cannot detect shorter peaks or locate activity exactly within a partial interval. Historical partial results remain useful if the latest live frame becomes stale; check response freshness and actual coverage.

Sampling reports starting/ending disk, adapter and GPU identifiers and `targetsChanged`. Metrics follow the existing automatic target selection on each capture; a changed target means the aggregate is not a fixed-device measurement. Long trends can be truncated to meet the response budget while keeping the full-window summary and its coverage.

## Updates and migration

Release packaging publishes/signs the server independently, creates its installer and portable archive, and emits a separate plugin archive. Use [the release procedure](../packaging/RELEASING.md) for signing and release preparation. Packaging itself does not change agent clients; registration is an explicit MCP installer task.

Desktop updates leave MCP untouched. Legacy companion transaction recovery remains supported, but existing bundled MCP copies receive no further desktop updates. Migrate registrations to the independent installation before deleting them or uninstalling the old desktop. Restart connected agent sessions after an MCP upgrade so their server processes use the new version. If Windows prevents replacement of a running server, close those sessions and retry.

See [the design](design/MCP-SERVER.md) and [implementation checklist](design/MCP-IMPLEMENTATION.md) for requirements, verification evidence and remaining acceptance work.
