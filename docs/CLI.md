# WinMon CLI guide

[All guides](USER-GUIDE.md) · [WinMon App](APP.md) · [WinMon MCP](MCP.md)

[Install](#install-and-update) · [Interactive monitor](#interactive-monitor) · [Commands](#snapshots-and-scripting) · [Incidents and history](#investigate-and-export-from-the-cli)

## Install and update

Download the WinMon CLI installer or portable ZIP from the [latest WinMon release](https://github.com/galenblakeman/WinMon/releases/latest). The Windows terminal app, `WinMon.Cli`, uses Spectre.Console and System.CommandLine; neither desktop nor Microsoft Store packages include it. See [migration from bundled releases](INSTALLER-MIGRATION.md).

Run `WinMon.Cli update check` to check for a newer stable release. `WinMon.Cli update install` verifies and downloads the matching signed update metadata/payload; an installed copy starts its own installer and exits. Portable copies download a verified ZIP and print its path for extraction after closing sessions. Neither command updates desktop, MCP or the shared network service, and there are no background update checks.

`update install` also removes old CLI installer downloads after seven days. Portable ZIP downloads stay where the command saved them.

The CLI installer offers an unchecked **Add WinMon.Cli to PATH for this user** option and explicit cleanup of a legacy installer-owned PATH entry. Open a new terminal afterward and run `WinMon.Cli`; for ZIP downloads, run `.\WinMon.Cli.exe` from the extracted folder.

Running `WinMon.Cli` without arguments opens the interactive monitor with saved preferences, just like `WinMon.Cli watch`. Use `WinMon.Cli --help` for the command list; launch options still follow `watch`.

## Build from source

To build from source:

```powershell
dotnet publish src/WinMon.Cli/WinMon.Cli.csproj -c Release -m:1 -p:UseSharedCompilation=false
$cli = './src/WinMon.Cli/bin/Release/net10.0-windows/win-x64/publish/WinMon.Cli.exe'
& $cli
& $cli watch --grouped --apps-only --top 20
& $cli watch --tab services --sort memory
& $cli watch --tab connections
& $cli snapshot --sort memory --top 15
& $cli snapshot --filter chrome --format json
```

Release publishing defaults to a self-contained Windows x64 single executable, with embedded debug symbols and uncompressed assemblies, matching the desktop app. Only `WinMon.Cli.exe` is needed to run; dependency `.pdb` files in the publish folder are optional debugging symbols. The published app includes the .NET runtime; override the target with `-r` when publishing for another supported Windows architecture.

## Interactive monitor

`watch` is a read-only, keyboard-driven app with five tabs:

| Key | Tab | Sorting and filters |
| --- | --- | --- |
| **F1** | **Processes** | CPU, memory, GPU, I/O, threads, handles and GPU memory; executable grouping, text/PID search, App only, session pins and Top/All. Individual memory is working set; grouped memory sums private bytes. |
| **F2** | **Services** | CPU/private memory/I/O/name; search, all/running/stopped status and host/worker totals. Name sorting requires All. Details identify shared services, hosts and worker processes. |
| **F3** | **Connections** | Receive/send rates, received/sent totals and TCP/UDP counts; owner/PID/address/port search, App only, pins and traffic periods. Details list endpoint protocols, addresses, ports and TCP states. |
| **F4** | **Usage** | CPU time, cumulative I/O, GPU time, process lifetimes and last activity; search and App only. Share uses the same total-machine busy-time denominator as the desktop. |
| **F5** | **Hardware** | Seven hardware sections with summaries and full device details. R refreshes on demand; no process sorting, filtering, Top or pins. |

![WinMon CLI watch in the Processes tab, with live CPU, memory, disk, network and GPU panels above the ranked table](example/example_cli_processes.png)

This live Windows Terminal capture shows WinMon CLI 6.0.2 on December 6, 2026, before the **GPU mem** column was added. Process names and readings reflect the capture machine.

Use **1–7** to sort in Processes, or **1–6** in other tabs; each sortable column heading shows its digit. Use **/** to edit the current tab's filter (Enter applies; Esc cancels or clears), **Up/Down/Page/Home/End** to select rows, and **Left/Right** to reveal additional columns. Numeric watch-table columns align to the right. The filter line appears only while a filter is being edited or is set. A column-navigation hint appears on the status line when columns are hidden. The first column takes the spare width, grouped processes show their member count (for example `×12`; Enter lists the PIDs), and the status line and key hints stay at the bottom of the terminal. The active tab has a `>` marker, including without color. The selected sort metric is brought into view automatically. **Enter** opens details; arrows/Page keys scroll, Left/Right pan long lines, and Esc returns. Each tab retains its own controls and selection.

**G** toggles process grouping, **A** App only, **T** cycles Top 5/10/15/20/50/All, **P** pins/unpins the selected application/service and **N** toggles Pinned only. Pins with a known executable path follow that executable across restarts, including its current PIDs in individual view; service pins use service names. Rows without a stable path remain session-only pins. A reused PID belonging to another executable cannot inherit a saved pin. In Services, **S** cycles status and **W** includes/excludes workers. In Connections, **R** cycles traffic periods: since start, 1 minute, 5 minutes and 30 minutes. **?** opens the full key guide.

Press **B** in any watch tab to enable or disable network traffic monitoring. The change is saved unless `--no-save` is active. Disabling releases only this CLI subscription; enabling connects to the installed service without installing or repairing it. Search-filter editing treats B as text.

**Space** freezes the displayed observations, including averaging windows, usage totals and health indicators, while collection continues. Press again to return to live data. Process and service CPU/I/O use the desktop's five-second window; GPU averages readable intervals and memory/counts use current observations. Usage remains cumulative rather than a five-second measurement. Startup, gaps, unavailable counters and partial traffic coverage are preserved. **Q** exits. **Ctrl+C** cancels and skips any queued keys. Both restore the terminal screen and cursor.

## CLI historical navigation

In `watch`, use **[** and **]** to move one retained observation, or **Alt+Left/Right** to move 60. Sampling continues while you inspect the selected moment. **Space** returns to Live. Historical Processes, Services and Connections follow the selected timestamp. Missing observations appear as unavailable. Historical Usage comes from uncompacted interval history ending at that timestamp. **U** cycles 60, 300 and 1,800 seconds. The note shows the actual period bounds and partial coverage. Memory budgets can shorten this recording independently of the resource chart. Press **?** to see these keys in Help.

When the terminal is wide enough, the live header shows local wall-clock time after **LIVE**, updating on each redraw. Pausing hides the live clock; history navigation shows the selected observation time. The screenshots above retain their original capture versions.

## Terminal layout and appearance

With at least 120 columns and 24 rows, the resource summary shows five panels in CPU, Memory, Disk, Network, GPU order. Titles, values, bars and histories share their resource color. CPU, memory, disk and GPU lead with percentages; Network leads with download speed and automatically scales to recent traffic. Below each bar: CPU clock in GHz, used/total RAM in GiB, disk throughput in MB/s, upload speed, and GPU memory or 3D. Histories cover 60 seconds, preserve gaps, and freeze with Space. The process table shows numeric metrics without a History column. Unavailable table values appear as a dash (—). The five-panel view ends at the boxes, leaving more process rows visible. Compact terminals with at least 24 rows show five lines in the same resource order, each with an aligned mini gauge and inline details: CPU clock, used/total RAM, disk read/write rates, download/upload rates and adapter name, and GPU memory or 3D. The 80x20 minimum keeps a numeric summary. Network uses download-rate units in every layout.

Interactive output uses UTF-8 so gauges and sparklines render as Unicode even when the shell starts with a legacy Windows code page. The CLI restores the original output encoding on exit; redirected output keeps its inherited encoding. Use a font with Unicode block characters, such as Cascadia Mono or Consolas.

The CLI header includes its build version. Keyboard shortcut hints and their brackets use bright cyan (`#00D8DB`), including sort digits and active-tab keys. Summary accents use orange CPU, blue memory, yellow disk, orchid network and turquoise GPU. The selected table row is highlighted across its full width. Values, gauge bars and resource histories share the corresponding color in every layout. `--no-color` and `NO_COLOR` keep the same readable text without resource colors.

Toggles show their state after the label (`[✓]`/`[ ]`, or `[x]`/`[ ]` without Unicode). The Memory history zooms to the range it covered in the last 60 seconds and its caption gives that range. A dark-blue highlight (`#264F78`) with light text marks the active tab and selected row; an arrow marks the active sort column. Enabled/live states are green (`#3FB950`), pins and paused/incomplete states gold (`#D29922`), and failures red (`#FF7B72`). Text labels, brackets, arrows and row markers preserve meaning with `--no-color` or `NO_COLOR`. Normal text/background use the terminal defaults; the accent palette targets dark terminals, and Spectre adapts colors to the terminal's supported color depth.

## Saved settings

Fresh CLI settings (including after `settings reset`) default to Top 10 on all four watch tabs. Existing saved row limits, including All (`0`), are preserved; `--top` overrides the active tab for one launch.

Interactive settings are saved separately from desktop settings in `%LOCALAPPDATA%\WinMon\cli-settings.json`: the last tab, per-tab sort/Top/App only/Pinned only, process grouping, Services status/Workers, Connections traffic period, network-monitoring preference and executable/service pins. Filters, selection, scrolling, details and pause are temporary. Keyboard changes save after a short debounce and on normal quit/Ctrl+C. Concurrent sessions merge changed controls instead of replacing each other's entire settings.

Explicit arguments override saved settings for that launch without saving those overrides. For example, `watch --tab connections --top 10 --network=false` temporarily changes the selected tab, its row limit and traffic subscription. Boolean options accept `--grouped=false` and `--apps-only=false`. Later keyboard changes save only the controls actually changed. An explicit finite Services limit falls back from a saved Name sort to CPU; explicitly requesting Name still requires All. `watch --no-save` loads preferences but does not save any interactive changes. `snapshot` remains independent of these preferences.

Use `settings show` to inspect saved settings, `settings reset` to restore defaults, and `settings set --network=true` or `--network=false` to change the saved traffic-monitoring preference. Saving this preference does not install or start a service; explicit `network install`/`network start` commands remain separate. If `settings show` cannot read the saved file, it reports an error and exits 1 without printing JSON. A missing file still yields defaults. In `watch`, read/write failures show a warning while monitoring continues, and invalid JSON is preserved before replacement.

When a watch settings save fails, pending changes stay in memory. Watch retries with increasing delays, tries again on exit, and clears the save warning after a successful write.

## Measurements and limits

Displayed memory uses the desktop's adaptive binary units (B, KiB, MiB, GiB, TiB). Table I/O and connection rates/totals use decimal byte units (B, KB, MB, GB, TB), and the network summary uses the desktop's adaptive KB/s–GB/s readout. Units appear beside each value in tables, details and text snapshots; for example, `2,048.0 MiB` becomes `2.0 GiB`, and small rates remain visible as `100 B/s`. JSON retains raw bytes/bytes per second and schema version 1.

The terminal requires ANSI support and at least 80 columns by 20 rows. Narrow layouts truncate rows and pan columns; all values and identities remain available through details. Use `--top 0` for All; finite startup limits may be 1–1000. All retains more process history and uses more memory. Resource/connection history is bounded to at most 30 minutes and the existing entry budgets, so requested traffic periods can have shorter coverage on busy systems. Service observations retain the existing two-minute window.

## Network traffic monitoring

Endpoint lists work without the optional traffic service. Network monitoring is enabled by default unless saved settings disable it. Use `--network=false` to disable it for one launch, or `settings set --network=true` to enable a previously disabled preference. Monitoring subscribes to an already-installed, authenticated local service and can start that installed service; it never installs, repairs or removes it. Outages retry every five seconds and a protocol mismatch requests an update. Missing or incomplete rates are not shown as zero. Without traffic collection, Connections falls back to TCP ordering while retaining the chosen sort preference.

![WinMon CLI Connections tab showing grouped process traffic, endpoint counts and an incomplete-readings warning](example/example_cli_connections.png)

This live WinMon CLI 6.0.2 capture from December 6, 2026 shows the 300-second traffic period. The warning marks incomplete per-process network readings; dashes in the table are unavailable values, not zero traffic.

Connections rows group the same executable's processes, matching the desktop. Traffic stays in Connections. Use `WinMon.Cli network start` to start and check an installed service. If it is missing, incompatible or not authorized for your account, explicitly run `WinMon.Cli network install` to install/repair, authorize the requesting account, start and verify it through the desktop's signed setup flow and administrator approval. Then run `WinMon.Cli watch --tab connections`. Setup requires a CLI build containing the signed service bundle; source builds without it explain how to enable monitoring through desktop WinMon. Store builds cannot run these service-management commands. Monitoring never triggers installation automatically, and setup does not save a desktop preference.

## Snapshots and scripting

Services, Connections and Usage also have standalone commands. Each supports `--format table|json`, `--filter`, `--top` (0 for all, otherwise up to 1000), `--duration` (1–60 seconds, default 1) and `--no-color`:

```powershell
WinMon.Cli services --format json --sort memory --top 10
WinMon.Cli connections --format json --filter 1234
WinMon.Cli usage --duration 10 --sort cpu-time --format json
```

Service sorts are cpu, memory, io and name. Usage sorts are cpu-time, io, gpu-time, processes and last-active. Connection sorts are pid and name; connections are individual endpoints, with raw addresses and ports in JSON. Endpoint observations contain no per-socket traffic counters. IPv4/IPv6 availability is reported independently.

Commands first establish a baseline, then collect once per second. Usage totals describe only this command's collection, including apps that exit during it; they do not read desktop session totals. JSON includes schema version 1, collection start/end, availability, gap/error state, observed valid seconds, truncation/count metadata and numeric entries. Null means unavailable. Services include shared-host groups and observed workers; their CPU/I/O averages use up to five seconds of this command's collection. Cancellation exits with code 130 without writing a partial report. Interactive `watch` and the existing `snapshot` schema are unchanged.

`observedSeconds` counts valid intervals for the requested command. An interval with neither IPv4 nor IPv6 available contributes zero to Connections coverage. An interval with no service enumeration contributes zero to Services coverage.

`WinMon.Cli hardware` prints the seven hardware sections shown in desktop **Tools → Hardware Info**: CPU, motherboard, installed memory/modules, graphics adapters, physical drives, local volumes and network adapters. Use `hardware --format json` for typed schema-version-1 JSON with raw units and per-section availability. Hardware reports do not wait for a performance sampling interval or require the optional network service.

Hardware output omits motherboard serial numbers, volume labels and adapter aliases by default. Use `hardware --include-identifiers` when you want those values in the report. No identifier preference or hardware inventory is saved. Unknown values remain unavailable; firmware specifications and disk health are reports from Windows, not live sensors or full diagnostics. Completed partial hardware reports exit 0; wholly unavailable reports exit 1; cancellation exits 130.

In watch, press **F5** or start with `watch --tab hardware`. Select one of seven section rows and press **Enter** for all device details. **R** refreshes the inventory in the background while keyboard input and resource sampling continue. Switching tabs retains the last report for this watch session. Hardware refresh is independent of paused resource history. The interactive tab omits identifiers; use the explicit command option above for a full report. Existing F1–F4 tab order and saved preferences are preserved.

`snapshot` takes a baseline, waits one second, then prints a table or JSON and exits. It supports the process sorts `cpu`, `memory`, `gpu`, `io`, `threads`, `handles` and `gpu-memory`, text/PID filtering and `--top 0` for All; it intentionally reports one measured interval. JSON uses raw bytes/bytes per second, explicit null readings and schema version 1. Use `--no-color` or `NO_COLOR` to suppress colors; redirected tables have no ANSI styling. Redirected `watch` output is rejected; use snapshots for scripts. Exit codes are 0 for a completed report/normal quit, 1 for failure, and 130 for cancellation; invalid arguments return a nonzero code.

`crashes --days 30 --format table` reads Application Error and Application Hang events already retained in the Windows Application log. It keeps the 2,000 newest matching events when the requested window exceeds that limit. It groups recurring signatures by application, module, exception code and fault offset. Versions remain in each group so a recurring failure can span updates. Use `--filter appname` to limit groups by application and `--format json` for schema-version-1 output. The coverage section reports whether the Application log could be read, whether the cap was reached, and the date of the oldest retained log event. Log rollover and the cap can limit the reported counts. Names are display-safe text and reports omit executable, module and report paths. The command does not start sampling or change settings.

The monitoring views do not terminate processes, change priority, control arbitrary services or create dumps. The explicit `network` commands manage only WinMon's network service. Process paths, publishers and endpoint details stay local unless you share the output.

## Investigate and export from the CLI

```powershell
WinMon.Cli incident record slowdown.wmincident --duration 30
WinMon.Cli incident record sustained-cpu.wmincident --metric Cpu --threshold 90 --for 10 --duration 300
WinMon.Cli incident record service.wmincident --metric ServiceCpu --target wuauserv --threshold 75 --for 10
WinMon.Cli incident watch .\Captures --metric Cpu --threshold 90 --for 10 --keep 20
WinMon.Cli incident inspect slowdown.wmincident --metric Cpu --peak --format json
WinMon.Cli watch --keep-history --record-trends
WinMon.Cli history trends --cli --days 7 --metric Cpu --format json
WinMon.Cli history investigate --cli --at 2026-11-29T15:49:24Z --metric Cpu --format json
WinMon.Cli history export --cli --kind traffic --seconds 300 --output traffic.csv
WinMon.Cli traffic --duration 20 --sort received --top 15 --format json
```

- **Incidents** share the desktop's bounded `.wmincident` format. `incident record` takes 30 seconds by default, or 1–300 seconds with `--duration`. With `--threshold`, it waits for one firing and keeps up to 30 seconds of lead-in and 15 seconds of follow-up. The 1–3600 second collection deadline includes follow-up and defaults to 300 seconds. If a rule never fires, the command exits 1 without saving a file. If it fires near the deadline, the file contains the follow-up recorded so far. The destination must be new. Add `--network` to include available account-scoped app traffic. The incident includes selected Windows events from the recording span, with explicit log coverage.
- **Unattended capture** uses `incident watch` with an existing output folder and a required threshold. It runs with redirected output and prints one path per saved bundle. A fault that stops the sampling or traffic task ends the command with an error. After firing, the rule must observe recovery before it can fire again. The command records one window at a time and waits at least 16 seconds between firings of the same rule. `--keep` accepts 1–100 bundles and defaults to 20. Rotation affects only bundles named by this command in the chosen folder. If a reader holds an expired bundle open, the watcher warns on stderr and retries cleanup as sampling continues. Use one watcher per folder. Ctrl+C saves the available observations for an in-progress incident, with Windows event coverage marked unknown if the query was canceled.
- **Thresholds** use the desktop rule engine and units. Machine CPU, memory, disk activity and GPU are percentages. `Process`, `ApplicationCpu` and `ServiceCpu` use percent of one logical processor. `ApplicationMemory` and `ServiceMemory` use private MiB. `Network` uses Mbps for the busier adapter direction. `ApplicationNetwork` and `ServiceNetwork` use Mbps for the busier app or service direction and automatically connect to the optional traffic service. `PrimaryDiskLatency` uses milliseconds. `PrimaryDiskTemperature` and `GpuTemperature` use Celsius when readings are available. Use an executable name or full path for an `Application*` rule and a service name for a `Service*` rule. CPU package temperature and secondary disk triggers require the desktop's device and sensor configuration.
- **Inspection** starts at a saved incident's selected moment. Use `--index` for a zero-based observation or `--peak` to select the highest recorded value. Supplying `--metric` without an index also finds that metric's peak. The report shows contributors where available, observed before/during/after averages and mapped events. Paging is measured in reads per second. Paging and commit utilization have machine readings only. For CLI threshold recordings it also shows the rule, its target or triggering process, and the measured value at the firing time. JSON includes raw units, observed process starts and stops, and event messages. Opening a saved incident uses the events in that file.
- **Recent CLI history** is opt-in per launch with `watch --keep-history`. It restores up to 30 minutes, subject to memory limits and sample age, and saves on normal quit or Ctrl+C. Use the usual history keys to browse it. Live Usage and traffic totals start fresh after a restart. `watch --record-trends` checkpoints process-free resource trends about once a minute and on exit. Both flags can be used together. The files are independent of WPF, and only one CLI writer can hold each archive at a time.
- **Longer trends** report 1 or 7 elapsed days of UTC minute buckets for a selected metric. JSON gives observed seconds, averages, peaks, peak timestamps and device or continuity information. Missing minutes have null readings. Temperature is in Celsius, disk latency in milliseconds, memory bytes in bytes, transfer rates in bytes per second and usage in percent. Select `CommitUtilizationPercent` for committed bytes as a percentage of the commit limit or `PagingReadsPerSecond` for paging read operations per second. **Investigate** opens the nearest retained observation within two seconds of `--at`, or finds the resource peak if no timestamp is given. Copy a `peakUtc` value from a trend report into `--at` while the corresponding detailed history is still retained.
- **Archive selection and CSV** use the desktop's `history.bin` or `resource-trends.json.gz` in Local App Data by default. Use `--cli` for the corresponding CLI file or `--file` to point to an archive beside a portable copy. For `history investigate` and `history export`, an explicit `--file` can also open an older saved snapshot and uses its original observation times. With **Keep history across restarts** on, the desktop checkpoints recent history about once a minute and saves it again on normal exit. Export kinds are `resources`, `processes`, `usage`, `services`, `connections` and `traffic`. Set `--seconds` to trim the range ending at the newest retained sample. Usage exports the recorded period. CSV uses the same columns as desktop exports and can replace an existing destination. The source archive is protected during export.
- **Traffic** collects its own 1–60 second window and groups process lifetimes by known executable path. The default 20-second window leaves time for the service to warm up. Sort by `received`, `sent`, `receive` or `send`, filter by name, path or PID, or use `--top 0` for all matches. JSON includes raw session bytes, delayed provisional byte rates, rate-member counts, observed seconds, service state and quality flags. Unknown owners remain separate by process lifetime. Unavailable traffic produces an empty report and exit code 1. An available report with limited coverage is marked incomplete. The command uses the installed service when available. `connections` continues to report endpoints.

## Read the desktop Usage archive

```powershell
WinMon.Cli usage-history --days 7 --ending 2026-11-11 --format json
WinMon.Cli usage-history --days 1 --file 'D:\Portable\WinMon\usage-history.json'
```

The CLI reads the [desktop archive](APP.md#usage-over-longer-periods) without writing it or starting sampling. `--days` accepts 1 or 7. `--ending` is an inclusive `yyyy-MM-dd` date and defaults to today. JSON preserves calendar bounds, time zone, observed seconds and raw app totals. It reports unknown running counts as null. Each CLI or MCP process collects its own live Usage totals separately.

An explicit `--file` returns an error when the archive cannot be opened. With the default path, a missing archive produces an empty report.
