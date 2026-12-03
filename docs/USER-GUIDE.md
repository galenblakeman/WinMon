# WinMon user guide

[Overview and download](../README.md) · [WinMon examples](example/README.md) · [Developer guide](DEVELOPMENT.md)

Detailed instructions for the desktop app and command-line monitor. Screenshots use illustrative data; see the gallery for capture version and provenance.

- [Install and run](#get-started)
- [Command line](#command-line)
- [Charts and gauges](#your-system-at-a-glance)
- [Processes](#see-the-app-behind-the-processes)
- [Services](#follow-windows-services-and-their-workers)
- [Connections and optional traffic monitoring](#see-which-apps-have-network-connections)
- [Session usage](#see-what-used-your-pc-this-session)
- [CSV export](#export-readings-as-csv)
- [History and automatic captures](#catch-the-spikeeven-after-it-passes)
- [Appearance and settings](#make-it-yours)
- [Updates](#updates)
- [Measurement limits and logs](#a-few-useful-details)

## Platform requirements

WinMon is distributed for Windows x64 and bundles .NET 10. The desktop installer's configured minimum is Windows 10 version 1607 (build 14393); the Store package manifest requires version 1809 (build 17763). These are packaging limits, not proof that every intervening Windows version has been tested. Use a Windows edition/version supported by [.NET 10's OS policy](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md).

See the [capture details](example/README.md#about-these-examples) for the WinMon version, Windows build and package configuration used in the examples. Older Windows releases, ARM emulation and installed Store behavior were outside the screenshot checks. Translucent system backdrops require Windows 11 build 22621 or later. Other systems use opaque theme colors.

## Get started

[Download the latest release](https://github.com/galenblakeman/WinMon/releases/latest), then choose how to run WinMon:

| Option | How it works |
| --- | --- |
| **Installer** | Install for your Windows account, with a Start menu entry and an uninstaller. |
| **Portable ZIP** | Extract into a writable folder and run `WinMon.exe`. The included `portable.flag` keeps preferences beside the app. |

WinMon targets **Windows x64** and bundles its .NET runtime, so no separate .NET installation is required. Ordinary monitoring runs without administrator rights or a network service.

For a standalone executable, create an empty `portable.flag` beside `WinMon.exe` before launching to enable portable settings. Otherwise, preferences are saved in `%LOCALAPPDATA%\WinMon\settings.json`. If that file cannot be read, WinMon starts with default settings and keeps the unreadable file as `settings.invalid.json` beside it. If that backup fails, saving defaults is blocked until the original can be preserved.

Developers can also create an [MSIX / Microsoft Store build](../packaging/msix/README.md) using the packaging tools. Store builds use Store-managed updates instead of the GitHub updater.

## Command line

The Windows terminal app, `WinMon.Cli`, uses Spectre.Console and System.CommandLine and has its own installer and portable ZIP. Neither desktop nor Microsoft Store packages include it. See [migration from bundled releases](INSTALLER-MIGRATION.md).

Run `WinMon.Cli update check` to check for a newer stable release. `WinMon.Cli update install` verifies and downloads the matching signed update metadata/payload; an installed copy starts its own installer and exits. Portable copies download a verified ZIP and print its path for extraction after closing sessions. Neither command updates desktop, MCP or the shared network service, and there are no background update checks.

`update install` also removes old CLI installer downloads after seven days. Portable ZIP downloads stay where the command saved them.

The CLI installer offers an unchecked **Add WinMon.Cli to PATH for this user** option and explicit cleanup of a legacy installer-owned PATH entry. Open a new terminal afterward and run `WinMon.Cli`; for ZIP downloads, run `.\WinMon.Cli.exe` from the extracted folder.

Running `WinMon.Cli` without arguments opens the interactive monitor with saved preferences, just like `WinMon.Cli watch`. Use `WinMon.Cli --help` for the command list; launch options still follow `watch`.

### Build from source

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

### Interactive monitor

`watch` is a read-only, keyboard-driven app with five tabs:

| Key | Tab | Sorting and filters |
| --- | --- | --- |
| **F1** | **Processes** | CPU, memory, GPU, I/O, threads and handles; executable grouping, text/PID search, App only, session pins and Top/All. Individual memory is working set; grouped memory sums private bytes. |
| **F2** | **Services** | CPU/private memory/I/O/name; search, all/running/stopped status and host/worker totals. Name sorting requires All. Details identify shared services, hosts and worker processes. |
| **F3** | **Connections** | Receive/send rates, received/sent totals and TCP/UDP counts; owner/PID/address/port search, App only, pins and traffic periods. Details list endpoint protocols, addresses, ports and TCP states. |
| **F4** | **Usage** | CPU time, cumulative I/O, GPU time, process lifetimes and last activity; search and App only. Share uses the same total-machine busy-time denominator as the desktop. |
| **F5** | **Hardware** | Seven hardware sections with summaries and full device details. R refreshes on demand; no process sorting, filtering, Top or pins. |

Use **1–6** to sort; each sortable column heading shows its digit. Use **/** to edit the current tab's filter (Enter applies; Esc cancels or clears), **Up/Down/Page/Home/End** to select rows, and **Left/Right** to reveal additional columns. Numeric watch-table columns align to the right. The filter line appears only while a filter is being edited or is set. A column-navigation hint appears on the status line when columns are hidden. The first column takes the spare width, grouped processes show their member count (for example `×12`; Enter lists the PIDs), and the status line and key hints stay at the bottom of the terminal. The active tab has a `>` marker, including without color. The selected sort metric is brought into view automatically. **Enter** opens details; arrows/Page keys scroll, Left/Right pan long lines, and Esc returns. Each tab retains its own controls and selection.

**G** toggles process grouping, **A** App only, **T** cycles Top 5/10/15/20/50/All, **P** pins/unpins the selected application/service and **N** toggles Pinned only. Pins with a known executable path follow that executable across restarts, including its current PIDs in individual view; service pins use service names. Rows without a stable path remain session-only pins. A reused PID belonging to another executable cannot inherit a saved pin. In Services, **S** cycles status and **W** includes/excludes workers. In Connections, **R** cycles traffic periods: since start, 1 minute, 5 minutes and 30 minutes. **?** opens the full key guide.

Press **B** in any watch tab to enable or disable network traffic monitoring. The change is saved unless `--no-save` is active. Disabling releases only this CLI subscription; enabling connects to the installed service without installing or repairing it. Search-filter editing treats B as text.

**Space** freezes the displayed observations, including averaging windows, usage totals and health indicators, while collection continues. Press again to return to live data. Process and service CPU/I/O use the desktop's five-second window; GPU averages readable intervals and memory/counts use current observations. Usage remains cumulative rather than a five-second measurement. Startup, gaps, unavailable counters and partial traffic coverage are preserved. **Q** exits; **Ctrl+C** cancels. Both restore the terminal screen and cursor.

### CLI historical navigation

In `watch`, use **[** and **]** to move one retained observation, or **Alt+Left/Right** to move 60. Sampling continues while you inspect the selected moment. **Space** returns to Live. Historical Processes, Services and Connections follow the selected timestamp. Missing observations appear as unavailable. Historical Usage comes from uncompacted interval history ending at that timestamp. **U** cycles 60, 300 and 1,800 seconds. The note shows the actual period bounds and partial coverage. Memory budgets can shorten this recording independently of the resource chart. Press **?** to see these keys in Help.

### Terminal layout and appearance

With at least 120 columns and 24 rows, the resource summary shows five panels in CPU, Memory, Disk, Network, GPU order. Titles, values, bars and histories share their resource color. CPU, memory, disk and GPU lead with percentages; Network leads with download speed and automatically scales to recent traffic. Below each bar: CPU clock in GHz, used/total RAM in GiB, disk throughput in MB/s, upload speed, and GPU memory or 3D. Histories cover 60 seconds, preserve gaps, and freeze with Space. The process table shows numeric metrics without a History column. Unavailable table values appear as a dash (—). The five-panel view ends at the boxes, leaving more process rows visible. Compact terminals with at least 24 rows show five lines in the same resource order, each with an aligned mini gauge and inline details: CPU clock, used/total RAM, disk read/write rates, download/upload rates and adapter name, and GPU memory or 3D. The 80x20 minimum keeps a numeric summary. Network uses download-rate units in every layout.

Interactive output uses UTF-8 so gauges and sparklines render as Unicode even when the shell starts with a legacy Windows code page. The CLI restores the original output encoding on exit; redirected output keeps its inherited encoding. Use a font with Unicode block characters, such as Cascadia Mono or Consolas.

The CLI header includes its build version (for example, `WinMon 4.1.0`). Keyboard shortcut hints and their brackets use bright cyan (`#00D8DB`), including sort digits and active-tab keys. Summary accents use orange CPU, blue memory, yellow disk, orchid network and turquoise GPU. The selected table row is highlighted across its full width. Values, gauge bars and resource histories share the corresponding color in every layout. `--no-color` and `NO_COLOR` keep the same readable text without resource colors.

Toggles show their state after the label (`[✓]`/`[ ]`, or `[x]`/`[ ]` without Unicode). The Memory history zooms to the range it covered in the last 60 seconds and its caption gives that range. A dark-blue highlight (`#264F78`) with light text marks the active tab and selected row; an arrow marks the active sort column. Enabled/live states are green (`#3FB950`), pins and paused/incomplete states gold (`#D29922`), and failures red (`#FF7B72`). Text labels, brackets, arrows and row markers preserve meaning with `--no-color` or `NO_COLOR`. Normal text/background use the terminal defaults; the accent palette targets dark terminals, and Spectre adapts colors to the terminal's supported color depth.

### Saved settings

Fresh CLI settings (including after `settings reset`) default to Top 10 on all four watch tabs. Existing saved row limits, including All (`0`), are preserved; `--top` overrides the active tab for one launch.

Interactive settings are saved separately from desktop settings in `%LOCALAPPDATA%\WinMon\cli-settings.json`: the last tab, per-tab sort/Top/App only/Pinned only, process grouping, Services status/Workers, Connections traffic period, network-monitoring preference and executable/service pins. Filters, selection, scrolling, details and pause are temporary. Keyboard changes save after a short debounce and on normal quit/Ctrl+C. Concurrent sessions merge changed controls instead of replacing each other's entire settings.

Explicit arguments override saved settings for that launch without saving those overrides. For example, `watch --tab connections --top 10 --network=false` temporarily changes the selected tab, its row limit and traffic subscription. Boolean options accept `--grouped=false` and `--apps-only=false`. Later keyboard changes save only the controls actually changed. An explicit finite Services limit falls back from a saved Name sort to CPU; explicitly requesting Name still requires All. `watch --no-save` loads preferences but does not save any interactive changes. `snapshot` remains independent of these preferences.

Use `settings show` to inspect saved settings, `settings reset` to restore defaults, and `settings set --network=true` or `--network=false` to change the saved traffic-monitoring preference. Saving this preference does not install or start a service; explicit `network install`/`network start` commands remain separate. Read/write failures show a warning while monitoring continues, and invalid JSON is preserved before replacement.

When a watch settings save fails, pending changes stay in memory. Watch retries with increasing delays, tries again on exit, and clears the save warning after a successful write.

### Measurements and limits

Displayed memory uses the desktop's adaptive binary units (B, KiB, MiB, GiB, TiB). Table I/O and connection rates/totals use decimal byte units (B, KB, MB, GB, TB), and the network summary uses the desktop's adaptive KB/s–GB/s readout. Units appear beside each value in tables, details and text snapshots; for example, `2,048.0 MiB` becomes `2.0 GiB`, and small rates remain visible as `100 B/s`. JSON retains raw bytes/bytes per second and schema version 1.

The terminal requires ANSI support and at least 80 columns by 20 rows. Narrow layouts truncate rows and pan columns; all values and identities remain available through details. Use `--top 0` for All; finite startup limits may be 1–1000. All retains more process history and uses more memory. Resource/connection history is bounded to at most 30 minutes and the existing entry budgets, so requested traffic periods can have shorter coverage on busy systems. Service observations retain the existing two-minute window.

### Network traffic monitoring

Endpoint lists work without the optional traffic service. Network monitoring is enabled by default unless saved settings disable it. Use `--network=false` to disable it for one launch, or `settings set --network=true` to enable a previously disabled preference. Monitoring subscribes to an already-installed, authenticated local service and can start that installed service; it never installs, repairs or removes it. Outages retry every five seconds and a protocol mismatch requests an update. Missing or incomplete rates are not shown as zero. Without traffic collection, Connections falls back to TCP ordering while retaining the chosen sort preference.

Connections rows group the same executable's processes, matching the desktop. Traffic stays in Connections. Use `WinMon.Cli network start` to start and check an installed service. If it is missing, incompatible or not authorized for your account, explicitly run `WinMon.Cli network install` to install/repair, authorize the requesting account, start and verify it through the desktop's signed setup flow and administrator approval. Then run `WinMon.Cli watch --tab connections`. Setup requires a CLI build containing the signed service bundle; source builds without it explain how to enable monitoring through desktop WinMon. Store builds cannot run these service-management commands. Monitoring never triggers installation automatically, and setup does not save a desktop preference.

### Snapshots and scripting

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

`snapshot` takes a baseline, waits one second, then prints a table or JSON and exits. It supports the six process sorts, text/PID filtering and `--top 0` for All; it intentionally reports one measured interval. JSON uses raw bytes/bytes per second, explicit null readings and schema version 1. Use `--no-color` or `NO_COLOR` to suppress colors; redirected tables have no ANSI styling. Redirected `watch` output is rejected; use snapshots for scripts. Exit codes are 0 for a completed report/normal quit, 1 for failure, and 130 for cancellation; invalid arguments return a nonzero code.

`crashes --days 30 --format table` reads Application Error and Application Hang events already retained in the Windows Application log. It keeps the 2,000 newest matching events when the requested window exceeds that limit. It groups recurring signatures by application, module, exception code and fault offset. Versions remain in each group so a recurring failure can span updates. Use `--filter appname` to limit groups by application and `--format json` for schema-version-1 output. The coverage section reports whether the Application log could be read, whether the cap was reached, and the date of the oldest retained log event. Log rollover and the cap can limit the reported counts. Names are display-safe text and reports omit executable, module and report paths. The command does not start sampling or change settings.

The monitoring views do not terminate processes, change priority, control arbitrary services or create dumps. The explicit `network` commands manage only WinMon's network service. Process paths, publishers and endpoint details stay local unless you share the output.

### Investigate and export from the CLI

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
- **Unattended capture** uses `incident watch` with an existing output folder and a required threshold. It runs with redirected output and prints one path per saved bundle. After firing, the rule must observe recovery before it can fire again. The command records one window at a time and waits at least 16 seconds between firings of the same rule. `--keep` accepts 1–100 bundles and defaults to 20. Rotation affects only bundles named by this command in the chosen folder. Use one watcher per folder. Ctrl+C saves the available observations for an in-progress incident, with Windows event coverage marked unknown if the query was canceled.
- **Thresholds** use the desktop rule engine and units. Machine CPU, memory, disk activity and GPU are percentages. `Process`, `ApplicationCpu` and `ServiceCpu` use percent of one logical processor. `ApplicationMemory` and `ServiceMemory` use private MiB. `Network` uses Mbps for the busier adapter direction. `ApplicationNetwork` and `ServiceNetwork` use Mbps for the busier app or service direction and automatically connect to the optional traffic service. `PrimaryDiskLatency` uses milliseconds. `PrimaryDiskTemperature` and `GpuTemperature` use Celsius when readings are available. Use an executable name or full path for an `Application*` rule and a service name for a `Service*` rule. CPU package temperature and secondary disk triggers require the desktop's device and sensor configuration.
- **Inspection** starts at a saved incident's selected moment. Use `--index` for a zero-based observation or `--peak` to select the highest recorded value. Supplying `--metric` without an index also finds that metric's peak. The report shows contributors, observed before/during/after averages and mapped events. For CLI threshold recordings it also shows the rule, its target or triggering process, and the measured value at the firing time. JSON includes raw units, observed process starts and stops, and event messages. Opening a saved incident uses the events in that file.
- **Recent CLI history** is opt-in per launch with `watch --keep-history`. It restores up to 30 minutes, subject to memory limits and sample age, and saves on normal quit or Ctrl+C. Use the usual history keys to browse it. Live Usage and traffic totals start fresh after a restart. `watch --record-trends` checkpoints process-free resource trends about once a minute and on exit. Both flags can be used together. The files are independent of WPF, and only one CLI writer can hold each archive at a time.
- **Longer trends** report 1 or 7 elapsed days of UTC minute buckets for a selected metric. JSON gives observed seconds, averages, peaks, peak timestamps and device or continuity information. Missing minutes have null readings. Temperature is in Celsius, disk latency in milliseconds, memory bytes in bytes, transfer rates in bytes per second and usage in percent. Select `CommitUtilizationPercent` for committed bytes as a percentage of the commit limit or `PagingReadsPerSecond` for paging read operations per second. **Investigate** opens the nearest retained observation within two seconds of `--at`, or finds the resource peak if no timestamp is given. Copy a `peakUtc` value from a trend report into `--at` while the corresponding detailed history is still retained.
- **Archive selection and CSV** use the desktop's `history.bin` or `resource-trends.json.gz` in Local App Data by default. Use `--cli` for the corresponding CLI file or `--file` to point to an archive beside a portable copy. For `history investigate` and `history export`, an explicit `--file` can also open an older saved snapshot and uses its original observation times. With **Keep history across restarts** on, the desktop checkpoints recent history about once a minute and saves it again on normal exit. Export kinds are `resources`, `processes`, `usage`, `services`, `connections` and `traffic`. Set `--seconds` to trim the range ending at the newest retained sample. Usage exports the recorded period. CSV uses the same columns as desktop exports and can replace an existing destination. The source archive is protected during export.
- **Traffic** collects its own 1–60 second window and groups process lifetimes by known executable path. The default 20-second window leaves time for the service to warm up. Sort by `received`, `sent`, `receive` or `send`, filter by name, path or PID, or use `--top 0` for all matches. JSON includes raw session bytes, delayed provisional byte rates, rate-member counts, observed seconds, service state and quality flags. Unknown owners remain separate by process lifetime. Unavailable traffic produces an empty report and exit code 1. An available report with limited coverage is marked incomplete. The command uses the installed service when available. `connections` continues to report endpoints.

### Read the desktop Usage archive

```powershell
WinMon.Cli usage-history --days 7 --ending 2026-11-11 --format json
WinMon.Cli usage-history --days 1 --file 'D:\Portable\WinMon\usage-history.json'
```

The CLI reads the [desktop archive](#daily-and-weekly-usage) without writing it or starting sampling. `--days` accepts 1 or 7. `--ending` is an inclusive `yyyy-MM-dd` date and defaults to today. JSON preserves calendar bounds, time zone, observed seconds and raw app totals. It reports unknown running counts as null. Each CLI or MCP process collects its own live Usage totals separately.

An explicit `--file` returns an error when the archive cannot be opened. With the default path, a missing archive produces an empty report.

## Your system, at a glance

Keep the whole picture in view while you work, play or troubleshoot. WinMon puts live resource readings above a shared timeline, so you can see how CPU spikes, disk activity and network transfers line up.

- **Watch the resources that matter.** Monitor CPU, physical memory, GPU, network throughput and up to two disk volumes. Hide individual chart traces to focus the view while recording continues.
- **Choose monitored devices.** Preferences → Monitored devices contains primary and optional secondary disk volumes, the network adapter, and the graphics processor. GPU defaults to Automatic, which follows the busiest engine across all GPUs. Choose a GPU by model name to keep its resource readings fixed to that device. A missing chosen GPU shows unavailable readings and stays selected until you choose another device or Automatic. Process GPU readings still cover all GPUs. Hardware sensors and Process traffic each have their own Preferences page and status indicator. History holds retention settings. Appearance holds the gauge peak marker and temperature units. All pages share Save and Cancel.
- **Compare now with a recent spike.** In Full and Compact views, a gauge with each resource reading shows its current level; the dark line marks its highest reading over the peak window. Preferences → Appearance → Gauges → Gauge peak marker offers **1, 2, 5 or 10 minutes**, defaulting to **2 minutes**, independently of the chart range. Arc gauges show a small peak-marker icon and value beside the CPU, memory, disk and GPU names. These small labels always use native values: used RAM, disk throughput or GPU memory where available, taken at the moment utilization peaked; otherwise the percentage remains. The large current readings stay the same. Hover a gauge or peak label, or focus a resource with the keyboard, for the peak value, local time and age in the resource tooltip. Network shows its download peak with the same icon, using a compact rate such as **8MB/s**. Its tooltip gives the full rate and automatic gauge scale; both use the peak window. An unavailable reading leaves its gauge and corner label empty.
- **Choose chart resources.** Open the gear beside the chart selector to show or hide plot series. Escape closes the popover. Each chart view, including each Focus resource, remembers its own series selections and time range between launches. Focus starts with only the selected resource, which stays checked. Disk Focus also shows throughput and response time for the focused disk. Gauges stay live regardless of which chart series you show. To restore the defaults, use Preferences → Appearance → Theme & Charts → Reset chart view settings and save.
- **Read the effective CPU clock.** The clock under the CPU gauge, in its details and in the CLI is the effective clock, as Task Manager reports it: Windows' base speed scaled by the processor performance Windows reports. It rises above the rated clock while boosting and falls at idle. It shows a dash for the first second after sampling starts or resumes. Hardware Info’s maximum clock remains the reported specification.
- **See why a tile changed.** Hover a resource tile, or focus its gauge, chart checkbox or compact box, for live CPU, memory, disk, network or GPU details.
- **Check memory pressure.** Memory details include **Paging reads / sec** (disk read operations used to resolve hard page faults, not faulting references or pages), **Standby** (reusable cached pages), **Modified** (pages requiring a write before reuse), **Free and zero**, and **Compression store** (the compression process working set, not the uncompressed size). Compression is unavailable when Windows does not expose that process. The existing cache value is labelled **System cache** and remains distinct from standby. The first paging-rate sample and missing counters show unavailable, not zero. Copy capture, automatic reports and resource CSV exports include the same meanings.
- **Find the busiest processes.** Rank by CPU, GPU, memory, I/O, thread count or handle count, with application icons and history sparklines that follow your selected metric.
- **Look beyond the latest number.** Switch between 2, 10, 30 and 60-minute chart ranges, subject to your retained history, and inspect earlier samples.
- **Choose how history looks.** Hover over **Chart** or its dropdown for descriptions of the chart types. The dropdown offers overlaid traces, aligned small charts, a heatmap timeline, one chart per logical processor and Focus choices for each configured resource. With hardware sensors enabled, it also offers a Temperature chart. Small multiples, Heatmap and Focus fit their labels beside the plot; Small multiples and Heatmap label each lane with its range, such as 0–100%. Focus: Network draws receive as a solid line and send as a dashed line on one scale. Focus: CPU shades the kernel share under the total. Focus: Memory fills the area under RAM in use and draws committed memory as a dashed line against the commit limit. Its legend sits inside the plot, with the other visible resource lanes below. Focus: Disk adds an I/O lane (read solid, write dashed) and a response-time lane, each labeled with its range. Focus: GPU adds a dotted dedicated-memory line. Readings Windows does not supply leave gaps. Overlay shades the area under its traces only when two or fewer resources are shown, so crossing lines stay readable. Disk choices include their drive letters. Choosing a hidden Focus resource shows it again. WinMon remembers the selection. Chart clicks, Capture mode and automatic capture markers work in every view.

- **Inspect each logical processor.** Choose **Logical processors** in the chart dropdown for a CPU history graph per logical processor, each on its own 0–100% scale. The grid starts directly with the processor cells, without a processor-count or scale header. The CPU gauge and process percentages still measure the whole machine. Click any graph to inspect an interval; arrow keys and Capture work as usual. Selecting this view restores CPU if hidden. Short cells use compact sparklines, with exact values in their tooltips.
- **Compare temperatures.** In the desktop app, the live **Focus: CPU** chart offers an **Enable sensors** button when monitoring is off. It opens **Preferences → Hardware sensors**. Turn on hardware sensors there and choose **Save** to make the **Temperature** chart available. It plots the CPU, GPU and configured drive temperatures that WinMon can read. Choose Celsius or Fahrenheit under **Preferences → Appearance → Theme & Charts → Temperature units**. A missing reading or a change of sensor breaks the trace. CPU, Disk and GPU **Focus** charts show available temperature readings alongside activity, with a thin temperature trace and a scale on the right. In **History → Longer trends**, select a temperature series to see its recorded minute peaks. To save evidence of a sustained spike, set a [temperature capture rule](#automatic-captures).

| Small multiples | Focus: Network |
| --- | --- |
| [![WinMon showing aligned resource charts with their labels beside the plots](example/example_small_multiples.png)](example/example_small_multiples.png) | [![WinMon showing a focused network chart with a throughput scale](example/example_focus_network.png)](example/example_focus_network.png) |
- **Give either section more room.** Collapse the chart with the chevron at the right of its header, or collapse the activity panel with the chevron beside its tabs. Headers stay visible; use the same chevron to restore a section, change the chart type or period or click Live/Capture to open the chart, or click an activity tab to restore that panel. WinMon remembers both collapsed states and the previous chart/panel split across launches. Monitoring and Usage recording continue while collapsed.
- **Keep it close.** Select **Top** in the title bar to keep WinMon above other windows, minimize it to the notification area, or bring it forward with a configurable shortcut. Its highlighted background shows when it is enabled.
- **Use less screen space.** Choose **View → Compact view** for the same live resource gauges, colors, details and configured peak marks shown in Full view. Resource names are plain labels in both views; chart-series checkboxes live inside the chart. The selected gauge style, including **None**, applies to both views. **Full** restores the dashboard and its size. Preferences → General → **Startup view** can reopen the last used view (the default), or always start in Full or Compact view. You can still switch views during a session. The File menu is available in Full view.

![WinMon Compact view with live CPU, memory, two disks, network and GPU gauges](example/example_compact.png)

## See the app behind the processes

Browsers and other applications often spread their work across many processes. Switch to **Grouped** to bring processes from the same executable together and see their combined CPU, memory and I/O activity. Switch back to **Individual** when you need to investigate a specific process.

Grouped GPU shows the busiest member; grouped memory uses private bytes to avoid counting shared working-set pages repeatedly.

## Find the process you need

Use **Top** immediately left of **Search** to set one list limit for Processes, Services, Connections, and Usage. Choose 5, 10, 15, 20, 50, or **All**. Each tab has its own **Sort by** dropdown and filters.

Search the ranked list by application name, executable name or PID. Turn on **App Only** to focus on processes observed with an application window, and use the **Windowed** / **Background** labels to understand each row. In Grouped mode, an executable is an app when any current member has an app window.

Click the **Threads** or **Handles** column heading to rank by that count. Hover over a process name for its publisher metadata and executable path.

Processes, Services and Usage keep units beside the numbers rather than in the column headings. Memory values automatically scale from B through KiB, MiB, GiB and TiB; I/O rates scale from B/s through KB/s, MB/s and larger units. Scaled values use one decimal place. The Services memory heading is **Memory**; its value is private memory. Usage shows **Share** as a percentage and I/O totals in adaptive byte units.

**Pin a process** using the pin beside its name or its row menu. Pinned rows stay above the rankings in pin order and do not count toward the Top N limit. Turn on **Pinned only** to focus on them. Pins and the Pinned only filter are saved when WinMon closes and restored when it reopens.

<details>
<summary>How pins behave across restarts and history</summary>

Individual processes and executable groups have separate pin lists. An individual pin follows one process lifetime, so an exited or restarted process stays marked exited and a reused PID cannot inherit it. Executable-group pins match new instances of the same executable.

Search and App Only filter both pinned and ranked rows. Pinned processes do not appear twice. Missing historical observations show “Not recorded at this sample”; gaps or uncertain observations show unavailable values. Thread and handle counts show the latest observation at the selected moment.

</details>

Follow the [Chrome grouping and pinning example](example/README.md#keep-an-app-in-view-as-rankings-change).

**Properties** and **Copy details** include file and product versions from the executable metadata, or a missing reading when unavailable. WinMon refreshes cached metadata when it observes a new process lifetime and retries read failures after 30 seconds. Captured history retains the metadata observed at the time. It describes the file read on disk, which can differ from a running image after an update.

For live individual processes, they also read the command line, user account, session, elevation and executable signer in the background. Properties shows a reading message while this runs. The signer describes the file currently on disk, which can differ from the running image after an update; its offline verification does not check current certificate revocation. Publisher is separately labelled as file metadata and is not a verified identity. Denied reads stay unavailable. Grouped and historical views do not read these additional details.

For an eligible live individual process, **More** and its row menu also offer **Suspend**, **Set CPU affinity** and **Efficiency mode**. Suspend asks for confirmation because waiting applications can hang too. WinMon allows one outstanding suspension per process lifetime and offers **Resume** only for suspensions it initiated. A successful Resume balances that one request; the process can remain suspended by another tool. Concurrent suspension changes by other tools cannot be restored exactly. WinMon refuses to suspend itself, critical processes, the desktop compositor or its network service. Before closing or updating, choose **Resume**, **Leave suspended** or cancel closing. Failed cleanup keeps WinMon open for a retry or an explicit decision to leave processes suspended. Crashes or forced termination can leave them suspended.

The affinity dialog selects logical processors for this lifetime only; at least one must remain selected. Processes spanning multiple processor groups cannot be changed. Efficiency mode explicitly enables execution-speed throttling and selects Idle priority; turning it off explicitly disables that throttling and selects Normal priority. Other combinations appear as mixed or unavailable. A failed priority change triggers an attempt to restore the prior throttling setting and reports any rollback failure. Availability depends on Windows support and process permissions; EcoQoS has limited effect on Windows 10. These changes are not saved for the next launch of the target application.

Select a process row to use the accent action bar: **Properties**, **Copy details**, **More**, and **End process** (or **End group**). **More** includes **Open file location** and memory-dump creation for eligible live processes; exiting WinMon waits for a dump in progress to finish. More and the row menu also offer Show in Connections and Show in Usage. Navigation selects the same executable (or exact process lifetime for pathless connections), preserves the captured moment and disables unavailable destinations. It clears restrictive search/App Only/Pinned only controls and changes Top to All only when needed to reveal the target. The same actions, plus pinning, remain available by right-clicking a row. Selection follows the process lifetime even when it falls out of the rankings or is filtered out; a reused PID cannot take over the selection. Group selections follow the executable, and switching between Individual and Grouped clears selection. Process termination retains its confirmation. Available actions depend on the selected process, Windows permissions, and whether you are inspecting history.

To make room, click the chevron at the end of the action bar. The bar slides away and leaves a slim strip with the selection's name; click **Show actions** to bring it back. Processes, Services, Usage and Connections share the choice, and WinMon remembers it.

Hover **Processes**, **Services**, **Usage** or **Connections** for a quick overview of that tab. Beside the activity tabs, the summary changes with the selected view. **Processes** shows the machine's process, thread and handle counts for the moment the table shows, live or captured. **Services** shows total services and how many are running at that moment. **Usage** shows total tracked app groups since the last reset and how many have a process running now. Counts of 100,000 or more are shortened, such as **152K**; hover for exact values. Unavailable service readings show a dash.

## Follow Windows services and their workers

Choose **Services** beside **Processes** to inspect local Windows services, including stopped services. Expand a service to see its hosting process and observed workers. CPU, private memory and read/write I/O totals follow the **Include worker processes** toggle; each metric row has a CPU history sparkline.

CPU and I/O values and rankings use the same five-second averaging window as Processes. Private memory uses the latest sample; sparklines show individual recorded intervals.

![Services view with an expanded worker tree and a shared host total](example/example_services.png)

*Illustrative service identities and measurements, captured from the native WinMon window.*

Search by service name, display name, process name or PID, filter by status, and sort by CPU, memory, I/O or name when showing all services. Services sharing a host appear under one host total, with no separate resource attribution to each service. Worker relationships are inferred from observed process ancestry.

**Workers** and **Pinned only** follow **Sort by**, ahead of the status filter. The pinned count appears beside the **Service / process** column heading. Use a service's pin button to keep its host group above the ranked list, without consuming a Top slot or duplicating the group. Pins follow service names through stops and restarts and are saved between launches. **Pinned only** hides unpinned groups; search and status filters still apply. A shared host's pin affects all its current services; expand it to pin or unpin an individual service. Process and worker rows keep their process icons. Pinned names absent from the selected live or captured frame remain saved but do not create placeholder rows.

Services uses the shared limit for unpinned service or host rows. Click a CPU, Memory, I/O or Name column header to change sorting. The **Sort by** dropdown and active-column arrow stay in sync. Search and status filters apply before the limit. Expanded workers do not count against it.

WinMon remembers the Services sort, status filter and **Workers** checkbox between launches, along with the shared Top limit, pins and **Pinned only**. Search and expanded rows last for the current session. Name sorting is available with **All**. Choosing a finite Top limit switches it to CPU sorting.

The selected service stays in the action bar when ranking or filters hide its row. Its status and action targets continue to refresh, including after a host restart. Selecting another row changes the target; historical or unavailable data disables service controls.

The service action bar offers **Properties**, **Copy details**, **Start**, **Stop** and **Restart**. Properties opens a read-only detail window. Right-click a service or process row for **View process**, **Copy details**, **Start**, **Stop** and **Restart**. Right-click selects the row; the menu keeps its captured target if the rankings change. Shared-host and process rows disable individual service controls. Service controls use the same availability checks and confirmations as the action bar.

**View process** opens the corresponding PID in the process view. **Copy details** copies the selected service or process identity, status, observation time, resource metrics, and associated services/processes, including while inspecting history. Start, Stop and Restart operate on the selected service; Stop and Restart require confirmation, and Windows requests elevation when needed. Service controls are disabled while inspecting history. Service history retains up to two minutes, subject to a separate memory bound; older service captures are unavailable. Driver services are outside this view.

## See which apps have network connections

WinMon remembers the selected activity tab (Processes, Services, Usage or Connections) between launches, including when the activity panel is collapsed or the app starts in Compact view.

Choose **Connections** for an app-first view of TCP connections and UDP endpoints. Instances of the same executable share one row; processes with unavailable executable paths stay separate. Open **Properties** for the complete endpoint list. Choose **Top** and rank by **Receive/s**, **Send/s**, **TCP count**, **UDP count**, **Received** or **Sent**, or choose **All**. Pin apps to keep them above the ranked rows without using a Top slot. **Pinned only** and **App Only** filter the list, and search matches names, PIDs and endpoints. Pins, ranking, Top and filters are remembered; search lasts for the current session. TCP and UDP endpoints are always included.

![WinMon Connections view showing executable rows, receive and send rates, traffic history and endpoint counts](example/example_connections.png)

*Illustrative endpoints and traffic measurements; the example does not require installing the optional monitoring service.*

The main table shows app identity, separate receive/send rates when enabled, and TCP/UDP counts. The traffic-period dropdown sits at the end of the filter bar, after Pinned only, with abbreviated minute labels. Received and Sent sorts rank by bytes for that period, with unavailable totals last. Long app names are shortened with their full text available on hover. The action bar shows app identity and cumulative received/sent totals. Rates stay in the table; full traffic details remain in the summary tooltip, Properties and copied details. Connections remains available when traffic monitoring is off: traffic ranking is disabled with an explanation, and saved throughput choices temporarily display **TCP count** instead. The saved choice returns when monitoring is enabled. When monitoring is off in the live desktop view, a setup strip above the list explains app download/upload rates. Its **Enable monitoring…** button opens Preferences → Process traffic without enabling it automatically. The strip disappears when monitoring is enabled or viewing Capture history. Store builds omit it because the optional service is unsupported. Local and remote endpoints and their states are in Properties. The **TCP · UDP** totals beside the activity tabs describe all available endpoints at the displayed live or captured moment, independently of filters and Top. Available traffic summaries cover all observed processes and protocols, rather than the selected adapter or filtered rows. TCP/UDP counts and history byte totals share a single row beside the tabs, without live rates.

Select an app for **Properties**, **Copy details** or **Show in Processes**. Properties includes the local and remote endpoints, executable path, protocols, states and available traffic totals. A known executable group opens Grouped Processes; a row without an executable path opens its owning PID. Navigation preserves the selected live or captured moment and validates the process lifetime.

**Capture** shows the endpoints and app traffic recorded with the selected resource sample. Endpoint collection continues while other tabs are visible. A combined 100,000-entry budget for endpoints, owner metadata and traffic readings can shorten connection history on busy systems. Enable **Preferences → History → Keep history across restarts** to checkpoint retained endpoints and traffic observations. Live traffic counters start a new session when you reopen WinMon. Samples without retained connection data show unavailable history. Traffic rates reflect the delayed measurement window for the selected sample.

Endpoint lists require no administrator rights, background service or driver. UDP shows local endpoints only; TCP listeners have no remote peer. Counts describe endpoints, not traffic volume. If Windows denies a table read, the view reports unavailable or partial readings rather than treating the failure as zero connections.

Optional **per-process network monitoring** adds received/sent rates and traffic-history sparklines to app rows, plus observed byte totals to selection and copied details. App traffic combines TCP and UDP across the executable's processes; rates describe the app rather than individual sockets. Network traffic rates throughout the gauges, charts, snapshots and Connections use decimal **KB/s, MB/s or GB/s**; adapter link speeds retain **Mbps/Gbps**. The tab summary shows **TCP · UDP · History: ↓ received | ↑ sent**, with the selected traffic period in its tooltip. The Connections totals tooltip explains that rates use a delayed, provisional five-second window, normally ending three seconds behind the current time; delivery delay can still make them incomplete. A lifetime's first observation establishes its byte baseline, so totals exclude counters already present at that observation. Known exited members retain their observed totals. Collection gaps keep totals visibly incomplete and suppress affected rates until a fresh window is available. Unavailable readings show dashes. Expired process-ID history rolls over without interrupting current traffic rates. Filtering does not reset totals; disabling/re-enabling or starting a new WinMon run does. Traffic history is retained with connection observations in memory; Connections CSV exports endpoints; Process network traffic exports observed lifetime counters and rates separately. See the setup instructions below for signed service setup and the [remaining native acceptance gates](design/PER-PROCESS-NETWORK-IMPLEMENTATION.md).

The traffic period offers **Last 1 min**, **Last 5 min** (default), **Last 30 min** and **Since start**. Received and Sent columns show observed bytes for that period; History plots combined receive/send traffic. Overall header totals ignore search, pins and Top. An ≈ prefix identifies incomplete coverage; hover for the recorded duration. Localhost endpoints are included. The period is remembered, and Capture ends the trace at the selected moment.

Signed desktop installers offer an unchecked **Install and enable per-process network monitoring** option. Selecting it runs service setup after WinMon is installed and enables monitoring for the installing user. A new service installation requires administrator approval. If approval is cancelled or setup fails, WinMon remains installed and you can retry in Preferences → Process traffic. The service remains separately removable.

When **Monitor network traffic by process** is enabled under **Preferences → Process traffic**, WinMon uses the current Windows account's traffic on a standard launch. Run WinMon as administrator to also include LocalSystem and other service accounts. With an older network service, startup can continue with account-scoped traffic until you update the service through **Repair**. WinMon keeps host-wide readings in memory for the elevated session and excludes them from restart history and automatic capture reports. An explicit export can still include captured traffic.

Preferences → Process traffic also offers optional **per-process network monitoring** in signed desktop builds. Save the enabled setting to install an administrator-protected Windows service with one UAC approval. Compatible authorized installations are reused without UAC; later launches never prompt automatically. When startup or live collection is interrupted, WinMon retries the installed service every five seconds after disconnecting, without elevation. Recovery preserves observed session totals, marks gaps incomplete and waits for fresh rate readings; traffic missed during a gap cannot be recovered. An incompatible service version still needs **Repair**. Disabling releases this app's collection without elevation and leaves the shared service installed. **Repair** and **Remove network monitoring service…** are explicit maintenance actions which can require approval. Removal affects every user and is also available in Windows Installed apps as **WinMon Network Monitoring Service**, independently of a portable or per-user WinMon copy. Unsigned development builds cannot install it, and Microsoft Store builds do not offer it. Connections shows live process/executable rates and observed session totals when collection is available. See the [native acceptance checklist](design/PER-PROCESS-NETWORK-IMPLEMENTATION.md) for validation status.

## See what used your PC this session

Choose **Usage** beside **Processes** and **Services** to see each app's total **CPU time**, **I/O** and **GPU time** since WinMon started, including apps that have already exited. Rows group processes by executable, like **Grouped**, and show how many processes each app ran and when it was last active.

**Share** compares an app's CPU time with all the time the machine was busy. **Not attributed** at the bottom holds busy time WinMon could not assign to an app, such as processes that started and exited between samples. Rank by any column, search by name or path, turn on **App Only**, and use **Copy** for a plain-text report. **Reset** starts the totals again from now.

Select an app for **Properties**, **Copy details** and **Open file location** in the action bar. Properties opens a read-only detail window. Right-click an app for **Show in Processes**: a running app opens live with its group selected, and an exited app opens Capture at the moment it was last active, while that moment is still in history. Live totals continue across in-app updates and are cleared when WinMon exits. In Capture mode, Usage instead sums complete recorded intervals over the chart-range duration ending at the selected sample. Its notice gives the actual start/end and identifies partial coverage. Copy, Properties and Usage CSV follow this period; period CSV adds until_utc and coverage_complete. Reset is available only in Live. Period observations have a separate 500,000-entry memory budget and can be restored with saved history; unavailable history is never replaced with session totals.

![WinMon Usage view showing session CPU time, I/O, GPU time and app rankings](example/example_usage.png)

### Daily and weekly Usage

In Usage, choose **Day** or **7 days**, then the ending date. Day covers that calendar date. The seven-day period includes the ending date and the preceding six days. Select different ending dates to compare periods. **Session** restores the live session view. Chart Capture selects the recent recorded period. Return to **Live** before changing the calendar scope.

Desktop WinMon records up to 35 calendar days of observed CPU time, process I/O and GPU time in `usage-history.json` beside settings. It records while running, including while hidden, and checkpoints about once a minute plus normal exit, update exit and session end. Activity before the first run, while WinMon is closed, or during a collection gap is absent. An unexpected exit can lose activity since the last checkpoint. The archive keeps its initial time zone and accounts for midnight and daylight-saving transitions. The desktop date picker and the CLI default ending date follow that zone when the computer changes zones. Checkpoints stay on their usual cadence when the system clock is corrected. It is independent of recent chart retention and **Keep history across restarts**. The footer states observed seconds and archive time zone. Weekly process counts sum daily lifetime observations, and current running counts are unavailable. Session Reset leaves this archive intact. Copy and Usage CSV export use the selected calendar period. Calendar CSV labels daily lifetime observations and leaves running-process counts blank.

The local archive contains executable paths and app metadata. WinMon preserves an unreadable archive and reports the problem in Usage. Close WinMon before copying, backing up or removing `usage-history.json`. Removing it starts a new archive on the next launch. Portable copies keep it beside `settings.json`. The file has a 32 MiB cap. A failed or oversized checkpoint preserves the prior complete file.

The CLI can also [read the desktop archive](#read-the-desktop-usage-archive).

## Export readings as CSV

In Full view, choose **File → Export CSV…**. The dialog starts with Processes, Services, Connections or Usage according to the active tab, and also offers resource history. Resource, process, service and connection exports can use all retained history or the current chart range. Live Usage totals cover the period since WinMon started or you last pressed Reset. While inspecting Capture, Usage exports cover the recorded period ending at the selected moment, using the chart-range duration. A normal Windows Save dialog lets you choose the destination.

CSV columns use stable English identifiers, UTC timestamps, invariant numbers and raw units such as bytes and bytes per second. Blank cells mean a reading was unavailable. Resource history includes gap rows. Process samples contain **retained observations**, not every process in every interval: WinMon omits many idle entries to limit memory, and their I/O includes files, network and devices. Usage totals include exited apps and a Not attributed row. Services export includes service names, numeric SCM states and host readings; shared services repeat host metrics, so do not sum those rows. Worker processes are excluded. Services history follows configured retention within a 120,000-observation budget, so busy systems can retain less. Connections export includes individual TCP/UDP endpoints and owners, regardless of the displayed grouping or filters, with availability flags for each address family. The separate Process network traffic export records one row per process lifetime per sample, including lifetimes without endpoints, with cumulative received/sent bytes, delayed receive/send rates and numeric ProcessNetworkQuality flags. Do not sum cumulative totals across samples. Unavailable rates are blank, and a missing traffic frame has an unavailable flag and blank counters. Both exports use bounded in-memory history. Empty or unavailable service/connection captures have a timestamp and availability flags with blank observation fields. Files are saved locally and may contain service names, network addresses, process names and executable paths; WinMon never uploads them. Export needs no administrator rights.

## Catch the spike—even after it passes

Open **History → Longer trends** and choose **Last 24 hours** or **Last 7 days**. The line shows observed one-minute averages. Peak marks show the highest recorded reading when a brief spike would otherwise blend into the average. Select a minute with the mouse, arrow keys, or Earlier/Later buttons to see its values, peak time and coverage. Network shows separate download and upload peaks. Click a peak mark to open details for that direction, or select a minute to use its higher peak. The chart stays frozen until you click **Refresh**.

To investigate lag, enable **Record network latency** under **Preferences → Monitored devices → Network** and enter up to three hostnames or IP addresses. WinMon rotates through the targets, scheduling at most one ICMP echo every five seconds overall. Each echo has a one-second reply deadline. Probes use Windows routing, while the traffic chart uses the selected adapter.

Select **Network** in **Detailed history** to see the latest nearby probe and its observation time. Diamonds mark recorded timeouts. In **Longer trends → Network**, ticks identify minutes with timeouts. Select a minute to see each target's average and peak reply time, replies, timeouts, and unavailable attempts alongside traffic. Unavailable attempts include name-resolution or routing failures. Minutes without recorded attempts have no probe summary. Turning off recording stops new probes and keeps the existing history within its retention limits.

**Physical memory used** shows RAM in use. **Commit utilization** shows committed memory as a percentage of the commit limit. **Paging reads / sec** shows how often Windows read from disk to resolve page faults. Each series has its own coverage, so a missing paging reading leaves a gap even when memory use was recorded.

**Open detailed history** jumps to the exact peak while that reading is retained. If it has rolled out of History, **Find saved incident** looks for an automatic capture in the configured capture folder that includes the same observation. When it finds one, History opens the incident at the peak with its recorded process contributors. Older trend archives retain the averages they recorded, so detail navigation for those minutes still opens a valid sample near the midpoint when available.

Select **Primary disk · Average response** or **Second disk · Average response** to investigate slow I/O. The graph shows milliseconds per transfer as reported by Windows. Its line weights the sampled response-time readings by observed time, and its peak marks show the highest sampled reading each minute. Missing readings leave gaps. The disk activity view provides throughput and active-time context. Process I/O in the incident covers all drives and devices.

WinMon records trends only while it runs, including minimized to the tray. Sleep, closed-app time and unavailable resources leave gaps; averages can hide brief spikes. Device and clock changes are marked rather than joined into a misleading line. Preferences → History → **Keep 7 days of resource trends** controls new recording. Turning it off keeps existing data; **Clear resource trends** removes this archive after confirmation without resetting Usage totals. The archive contains resource averages and device labels, and is stored beside settings (beside the executable in portable mode). It installs no service and cannot backfill earlier days.

The **Compare periods** tab compares three adjacent windows relative to the selected moment: Before is −15 to −5 seconds, During is −5 to +5 seconds, and After is +5 to +15 seconds. Each window includes its start and excludes its end. Resource and process values are arithmetic means of valid retained observations, with sample counts in parentheses. The process table shows up to 10 lifetimes ranked by absolute During minus Before change; positive and negative changes are both included. Processes without a comparable baseline follow those with a measured change. Missing, compacted or unavailable observations are not zero, and gaps are not interpolated. Counts can differ between periods and processes; these are observed sample means, not complete time-weighted measurements. Near the end of the recording, After may be partial or unavailable until you Refresh. **Selected moment** retains the original contributor table. Network process values use retained receive + send rates across all adapters; disk process values use all process I/O, not physical-disk attribution. Changes are clues, not a diagnosis of the slowdown.

In Full view, choose **History** at the upper right of the chart or **View → History** to open the History window with a frozen copy of the retained recording, initially at the CPU peak. Choose a resource and **Find peak**, click the timeline or use Left/Right and Home/End to navigate observations. The process table ranks contributors for the selected resource; network uses retained receive + send rates across all adapters, and process I/O is not physical-disk attribution. Observed starts/stops require complete adjacent inventories without collection gaps. Monitoring continues while the window stays frozen; **Refresh** in the upper-right loads the latest recording and preserves the selected resource and moment when still retained.

![History investigation at the recorded CPU peak](example/example_history.png)

Choose **Pause view** at the left of the chart footer to hold the chart and activity pane at the latest recorded moment. The footer shows **Paused at** with that timestamp. Click a chart point to review its resource readings and activity. **Reviewing** shows the selected timestamp separately from the pause time so you can compare nearby events. Recording and the top readouts stay live. Choose **Resume live** in the same spot to return to the rolling chart. The range buttons stay at the right of the footer, below the time axis.

![WinMon historical capture showing interval resource readings and the process table at the selected time](example/example_snapshot.png)

Press **F8** anywhere in the dashboard to pause or resume. Use **Left / Right** on the chart to step through samples or **Home** to jump to the oldest visible sample. Choose **Resume live** in the chart footer or capture card, or press **End** on the chart or **Escape** to resume live updates in the chart and activity pane.

**Copy capture** copies the selected moment’s resource summary, displayed process rows and recorded connection groups as plain text. Capture mode groups processes by executable and limits each section to 10 apps; a triggering app outside the top 10 stays included. Connection details include up to five connections per app, ranked by receive + send rate, with omitted counts. Paths and app traffic totals for the selected period are included, with coverage warnings. Pins do not add extra capture rows. Live Top and grouping choices return when leaving Capture mode. Search and ranking choices still apply. Reports include timestamp/time zone, measurement scope, units, unavailable readings and coverage notes. When Services or Usage is active, the report also appends that view using its current filters and Top selection. Services include host/worker scope and shared-host attribution; Usage includes its selected period and coverage. Copying keeps the capture open; expired samples cannot be copied and missing connection history is never replaced by live endpoints.

History defaults to 30 minutes for new installations, with configurable retention up to 60 minutes. Existing saved retention choices are preserved. Available history can be shorter on busy systems. By default it is cleared when WinMon exits, except across an in-app update. Turn on **Keep history across restarts** under Preferences → History to checkpoint recent resource, process, service, connection, traffic and period Usage history on this device. WinMon checkpoints about once a minute while sampling and saves again on normal exit or Windows sign-out. Reopening WinMon restores only samples still within the selected retention period, even after a reboot. Live Usage totals start fresh; recorded period Usage remains available for restored captures. Live traffic starts a new session and never continues restored counters. After an unexpected exit, readings collected since the last successful checkpoint may be missing. In Capture mode, a shared coverage line above the activity table shows the active view's actual retained span and whether the selected moment was recorded. Hover it for all four views' bounds, configured limits and restart behavior. A retained span can contain gaps; memory limits and unavailable selected observations remain explicit.

Select a point in History and click **Save incident…**. The dialog shows that moment and offers **±30 seconds** (the default), **±1 minute**, **±5 minutes**, or **Entire recording**. Edit the file name and use **Change…** next to the location to choose a different folder, then click **Save**. A shorter export includes whichever observations are available on each side of the selected point. Exporting leaves History retention intact. The compressed `.wmincident` file includes resource/process readings, app traffic, observed starts/stops, Windows events in the exported span, the selected resource and the selected moment. **File → Open incident…** and the History window’s **Open incident…** action replace the History window’s recording while live sampling continues. **Refresh** returns to retained live history. Files include process names, executable paths and saved Windows event messages. Review them before sharing. Socket endpoints, service inventories and live Usage totals are excluded. The limits are 64 MiB compressed and 256 MiB decoded. A save that exceeds a limit leaves an existing destination intact.

The Events pane stays beside process contributors and Compare periods. Opening or refreshing live History reads up to 250 of the newest selected events from each of the Application and System logs for the frozen recording span. The read has a five-second budget. The coverage line identifies unreadable, incomplete or timed-out logs. Severity markers use shapes as well as color. Use Ctrl+Left/Right on the timeline to step between event markers, or select an event in the list. Select a marker or event to jump to the nearest observation within two seconds; otherwise it is shown between observations. The list follows the same 15-second before/after selection window as Compare periods. Clock jumps can make event positions approximate. A crash links to a retained process only when its PID and creation time both match. Opening an incident uses only its saved events and coverage, including unknown coverage in older files; Refresh returns to live history and queries local logs again. These events give timing context and do not establish causation.
Network process rankings and comparisons use the service's delayed, provisional receive + send rates. These cover all adapters and can differ from the selected adapter's system graph. Missing, warming-up, incomplete, discontinuous or unavailable traffic stays unavailable, rather than using CPU or zero. The optional per-app network service must have been recording during the incident.

### Automatic captures

Open **Preferences → Automatic captures** or choose **Auto Captures → Automatic capture settings…** in the chart toolbar. Turn on **Automatic captures**, configure the rules you want, and select **Save**. **Built-in triggers** includes a machine-wide CPU rule, such as **CPU above 90% for 10 s**, and **Any one process**, which measures a process's CPU use as a percentage of one logical processor. A rule waits for its cooldown and for the reading to drop clearly below its threshold before it captures again.

- **Capture activity from a specific app or service.** In **Apps & services**, select **Add rule**. Choose the target type and enter an exact executable name (with or without `.exe`), an absolute executable path, or a Windows service name such as `wuauserv`. Choose a metric and set its threshold and duration. Select **Add to list**, repeat for any additional rules, then select **Save**. Each metric supports up to eight targets. Name matching ignores case and combines matching processes. CPU uses percent of one logical processor, memory uses private MiB, and network uses MB/s in the busier receive or send direction. Network rules need per-app monitoring with usable coverage. Service rules include observed workers and skip shared service hosts. Use **Edit rule** beside a rule to change or remove it. **Report options** sets the cooldown duration, which applies separately to each rule.
- **Capture sustained disk latency.** In **Built-in triggers**, enable a drive's **Average response** rule and set the threshold in milliseconds and a duration. Missing readings and volume changes interrupt the sustained measurement. Reports show the measured peak and rank process-wide I/O for context.
- **Capture sustained heat or a performance limit.** In **Built-in triggers**, enable a temperature rule for CPU, GPU or a configured drive. Set its threshold in Celsius, regardless of the display unit, and set how long the reading must stay at or above it. CPU temperature needs a usable reading from the hardware sensor service. CPU performance-limit and GPU thermal-limit rules use the time the limit stays active. Missing readings and sensor changes reset the duration.

Sampling gaps restart the sustained-duration count. When a rule fires, WinMon marks the moment with a triangle in the resource's color and saves a text report immediately. It also saves a matching `.wmincident` with up to 30 seconds before and 15 seconds after the trigger. If you exit during those 15 seconds, WinMon saves the observations collected so far. During Windows sign-out it attempts the same save within its shutdown deadline. Copy the incident to another folder to keep it beyond the newest 200 captures.

Open **History → Saved incidents** to browse up to 200 bundles in the configured automatic capture folder. Select one to see its recorded time, metric or trigger, target when available, and saved event coverage. Press **Enter** or choose **Open detailed history** to jump to the saved selection. Use **Refresh** to rescan the folder and **Open incident…** for files elsewhere.

To attribute requests on a slow volume, enable **Trace volume I/O during disk incidents** in **Preferences → Automatic captures → Report options** and run desktop WinMon as administrator. An automatic disk activity or average-response trigger starts a trace for its primary or secondary volume. The trace records up to eight seconds after it starts. Reopen the saved incident and choose **Volume I/O** for the issuing processes, completed read and write totals, and the share of observed requests and bytes that could be attributed. The same tab shows when capture was unavailable or shortened.

The trace supports a drive letter mapped to a single disk extent. It counts completed physical reads and writes within that extent. The coverage summary shows requests crossing its boundary and events lost by Windows. Lost trace events cause WinMon to withhold process attribution for that recording. The comparison table in History continues to show process-wide I/O.

The chart toolbar shows **Auto Captures** beside **History** while capture rules are enabled or captures are available. Choose it to open the captures menu.

Click a marker, or choose a capture from **Auto Captures** in the chart header, to open Capture mode at the peak; **Ctrl+Left** and **Ctrl+Right** step between captures. The capture card names the rule and offers **Open report**. Once a peak leaves history, its marker opens the saved report instead. Reports and incidents go to `%LOCALAPPDATA%\WinMon\Captures` (or a `Captures` folder beside a portable copy) unless you choose another folder. Closing WinMon or restarting for an in-app update waits for pending capture writes.

Automatic reports include top 10 executable groups ranked by the triggering resource and top 10 connection groups ranked by combined observed receive/send rate, without view search or app filters. Each app includes up to five connections with omitted counts, executable paths and observed app traffic totals for the five-minute period ending at the peak. An Any one process trigger remains included even if it falls outside the process limit. Disk and network reports identify process readings as total I/O because Windows does not break these counters down by drive or adapter. Connection sections include observed local/remote endpoints, protocols, TCP state where available and app traffic. App traffic spans all adapters and protocols, so it need not match the selected-adapter trigger. Without traffic monitoring or retained connection history, the report explains what is unavailable. A notification for each capture is optional.

With a service that supports endpoint traffic, reports also include receive/send rates and observed byte totals per process-lifetime endpoint pair. Rates use the service's delayed five-second window; totals start at the monitoring baseline and do not recover traffic from before monitoring began. UDP entries describe observed peer flows. Endpoint-pair totals can combine successive TCP socket sessions that reused the same addresses and ports; they do not establish exact connection duration. Older services still provide app traffic, with endpoint traffic explicitly unavailable. Collection and history limits can omit endpoint detail while app totals remain available. Reports contain network addresses, so review them before sharing.

## Make it yours

On the **Theme & Charts** tab under **Preferences → Appearance**, choose System, Light, Dark or an additional appearance and select a chart palette. Changing appearance selects its matching palette while you are using Classic or the previous appearance's matching palette. Once you choose another palette, it stays selected through appearance changes.

The chart preview combines the selected theme and palette before you save. Every chart palette shows seven swatches in the same order as the editor. Palettes adapt their lightness for readable charts and labels. Colorblind, Signal, high-contrast, Copper and Gunmetal distinguish resources under simulated red-green and blue-yellow color blindness; Colorblind also uses distinct line patterns. See the gallery to compare Neon, Arcade and Tropical.

Open **Preferences → Appearance → Custom palettes** to see your named palettes. Choose **New palette…** or **Edit…** to set a name, six resource colors, and the Focus temperature color. Use the swatches or `#RRGGBB` fields to edit colors. **Copy from palette…** copies colors from a built-in or custom palette, and **Undo palette copy** restores the previous colors. The editor shows adjusted colors when the current appearance needs them. Choose **Done** to update your draft and **Save** to apply Preferences. The row menu includes **Use for charts**, **Duplicate…**, **Export palette…**, and **Delete…**. On **Theme & Charts**, turn on **Preview CPU Focus** to see the temperature trace for the selected palette.

Use **Import…** to add one or more palettes from a WinMon palette file. The confirmation shows the names that will be added. If a name is already in use, WinMon adds a numerical suffix. **Export palette…** and **Export all…** write portable JSON files containing the original colors, including any edits accepted with Done. Cancelling Preferences discards pending library changes. Exported files stay on disk.

Candy and Porcelain offer warm light surfaces; Midnight, Evergreen and Wildberry offer darker colors. Copper and Gunmetal add a fine brushed finish. Additional translucent appearances are described below.
**Frost**, **Sapphire**, **Crystal**, **Slate** and **Prism** add translucent window finishes. Frost is light glass; Sapphire is deep blue glass. The title bar finish also fills the space beneath the native window buttons. Crystal uses bright cool edges, Slate has the strongest frosted panels, and Prism has a subtle blue-violet sheen. Charts and process data keep dark, readable surfaces. On Windows 11 build 22621 or later, WinMon uses the system Acrylic or Mica backdrop when available; elsewhere these themes keep their colors with opaque surfaces. Windows high contrast always uses system colors.

Choose how the resource gauges look under **Preferences → Appearance → Gauges**: **Bowl** (the default), **Needle**, **Segmented arc**, **Left bar**, **Bottom bar**, **Segmented bar** or **None**. The **Gauges** tab previews the six resource gauges in the selected style. Every style keeps the same height, so the chart doesn't move when you switch. **Bowl** and **Segmented arc** hold the reading inside a nearly round arc, with the detail line below. **Needle** draws a half-circle dial with the reading underneath; its detail line, such as clock speed or memory in use, appears when you hover the tile. Radial gauges sit below the resource name for clearer spacing. The full-view gauge row uses the window's full content width, with the same tile margins as Compact view. **None** hides the gauges.

See [Light appearance and additional palettes](example/README.md#appearance-examples) in the examples.

<details>
<summary>Compare palettes and view Preferences</summary>

| Neon | Arcade | Tropical |
| --- | --- | --- |
| [![Neon palette with vivid cyan, pink, lime and violet chart colors](example/example_neon.png)](example/example_neon.png) | [![Arcade palette with saturated primary and secondary chart colors](example/example_arcade.png)](example/example_arcade.png) | [![Tropical palette with warm colors balanced by blue and teal](example/example_tropical.png)](example/example_tropical.png) |

The three custom palettes retain their supplied hues; lightness changes where a theme needs more contrast. Open an image for the full-size view.

![WinMon Appearance settings with a combined theme, Neon chart palette and resource gauge preview](example/example_settings.png)

The Preferences image above is from the installer/portable configuration. Store builds hide the GitHub update controls and use Store-managed updates. Their **Start WinMon when I sign in** uses the package's startup task, so WinMon also appears in Windows **Settings > Apps > Startup**. If you turn it off there, or a policy decides, WinMon's Preferences say so and leave the change to Windows:

![WinMon Store Appearance settings with the combined preview and no Updates section](example/example_settings_store.png)

</details>

The Preferences sidebar lists **General**, **Appearance**, **Monitored devices**, **History**, **Hardware sensors**, **Process traffic**, and **Automatic captures**. Installer and portable builds also have **Updates**. Hardware sensors and Process traffic show **On**, **Off**, or **Unavailable** beside their sidebar labels. **Save** applies settings across sections. Reopening Preferences returns to the last section you viewed during this app session, even if you closed it without saving. Appearance has **Theme & Charts**, **Gauges**, and **Custom palettes** tabs. History separates recent history from longer trends. General starts with sign-in, view at startup and system tray behavior, followed by the **Show or hide WinMon** shortcut and language. The shortcut defaults to **Ctrl+Shift+M**. Use **Reset shortcut** to restore it.

Press **Ctrl+E** to open Export CSV, **Ctrl+P** to open Preferences, or **Ctrl+Shift+I** to open Hardware Info in Full or Compact view. In Full view, **Help → Keyboard shortcuts** lists the bindings by where they work. The Global section shows the current show/hide binding, **Off** when disabled, or an unavailable status if Windows could not register it. Press **Esc** to close the reference.

After sleep or a display change, WinMon waits three seconds for monitors to reconnect before recovering its window position. It remembers the monitor chosen by dragging, resizing or Windows-key placement shortcuts during the current run. If that monitor stays disconnected, the window remains accessible on another display and returns when its monitor reconnects. Moving the window yourself chooses a new position.

**Preferences → Monitored devices → Network interface** defaults to **Automatic** and shows the current adapter. Automatic switches to another connected adapter on the first sample after WinMon detects that its current one disconnected. You can choose a specific Ethernet or Wi-Fi interface, including one that is currently disconnected. A manual choice stays selected if that interface disconnects, and its readings show as unavailable until it reconnects. Changing the choice starts fresh rate and total measurements.

Choose **Windows display language** or select English, Simplified Chinese, Russian, Spanish, Brazilian Portuguese, German, Japanese, French, Polish or Korean in Preferences. Language changes apply when you save.

**Tools → Hardware Info** opens a dedicated dialog with CPU, motherboard, RAM, graphics adapters, physical drives, local volumes and network adapters in expandable sections. Collapsed headers show a short summary on the right; expand them for the full details. Refresh the snapshot or copy the complete report, including collapsed details, for troubleshooting. Monitoring continues while Hardware Info is open.

**Help → About WinMon** opens a separate dialog. It shows the installed version, copyright, MIT license and GitHub source link. Installer and portable builds share the existing update checker: **Check for updates** reports the result here, and **Update now** appears when an update is available. Updating closes About and uses the main window’s existing download, cancel and restart flow. Microsoft Store builds show that updates are Store-managed and offer no GitHub update actions.

Choose **Help → WinMon Guide** in Full view or press **F1** in either view. Start with **Common tasks** to investigate a spike in History, find a busy app in Processes or save a shareable incident. **Feature reference** covers the dashboard controls and includes an illustrated chart walkthrough. Select a topic to see its steps. The topic list moves above the instructions in a narrow window.

**Open History** closes the Guide and opens the History window. Actions such as **Show Processes**, **Show chart controls** and **Show Export** point out the named control in the dashboard. Reopening the Guide during the same session restores the selected topic and its scroll position.

## Performance Tests

Open **Tools → Performance Tests…** from the Full window. Choose **CPU/GPU Stress Test**, **Memory Speed Test**, **Disk Speed Test**, or **Network Speed Test** in the sidebar. Configure the selected test and choose **Start test**.

Only one test can run at a time. You can switch pages while a run continues. The footer shows the active test and its **Stop test** button. Return to a page to view or copy its result. Close the window during a run to choose whether to stop the test and wait for cleanup. The main monitor can close while Performance Tests stays open.

Use `WinMon.exe --performance-tests` to open the window directly. The existing `--stress-test`, `--memory-speed-test`, `--disk-speed-test`, and `--network-speed-test` shortcuts open the corresponding page in the same window.

## Network Speed Test

Select **Network Speed Test** in Performance Tests.

Choose **Automatic (M-Lab)** or **Cloudflare** under **Provider**. Read the selected provider's consent text and select **Start test**. Changing providers clears the previous results and asks for consent again.

The chart overlays download and upload from their own start times, with download in Mbps on the left axis and upload in Mbps on the right. The result shows the server and the amount of test data transferred. **Stop test** cancels an active run. **Run again** starts a fresh test with the selected provider. The results reflect your connection to that provider's server, including any VPN on the route.

- **M-Lab** selects a nearby server and streams data over one secure WebSocket per direction for up to about 10 seconds. Each chart point shows the rate over a sampling interval, and the chart uses a fixed 10-second scale. If a transfer is interrupted, the result keeps available readings and identifies the interruption. **TCP latency** is the minimum round-trip time the server reported during the test. M-Lab publicly publishes test data, including your public IP address. [M-Lab privacy policy](https://www.measurementlab.net/privacy/) · [M-Lab acceptable use policy](https://www.measurementlab.net/aup/)
- **Cloudflare** times increasingly large HTTPS requests. Each chart point shows the rate for one request. The chart scales to include the last completed request in either phase. **HTTP latency** is the median round-trip time of three requests before the transfers. Cloudflare receives your IP address and test traffic. [Cloudflare speed test privacy information](https://speed.cloudflare.com/) · [Cloudflare terms of use](https://www.cloudflare.com/website-terms/)

## Stress test

Select **CPU/GPU Stress Test** in Performance Tests.

Choose **CPU + GPU**, **CPU**, or **GPU**, then select a graphics adapter if needed and choose the duration. WinMon defaults to **CPU + GPU** when it finds a compatible adapter and **CPU** otherwise. Expand **Temperature limits** to set an optional stop temperature for a device that has a live sensor reading. Select **Start test**. CPU load ramps up automatically and holds at full load. The preview next to the configuration shows how busy each logical processor is in CPU-only mode. GPU and combined runs show the rendered workload. The chart pairs utilization on the left with available temperatures on the right. In combined runs both temperatures share the same scale. Labeled lines mark configured stop limits. For brief CPU sensor misses, the chart holds the last valid temperature for up to two sensor updates and less than eight seconds before showing a gap. Temperature stops still use fresh readings. Select **Stop test** to end early. The chart and the last preview stay visible with peak readings and the reason the run ended.

The results show CPU throughput in millions of arithmetic iterations per minute and GPU throughput in billions of workload pixels per minute. Scores use completed work measured after ramp-up and normalized to one minute. Compare runs with the same workload mode and score version, shown in the results table. An interrupted run can show partial throughput if enough work was recorded to produce a sample.

GPU workloads render offscreen on the selected adapter. The chart shows sampled utilization of that adapter's 3D engines.

The window uses the saved WinMon appearance and temperature unit. If the appearance is **System**, the window follows Windows light and dark mode. CPU temperature needs the optional hardware sensor service. GPU temperature depends on the selected device and driver.

## Monitoring overhead

WinMon samples once per second and keeps recording while hidden or minimized, without drawing the dashboard. CPU and memory use depend on process count, retained history and enabled features. The November 9 profile of 4.0.6 averaged 0.25% of machine CPU and 162.5 MiB working set over 150 seconds on a 12-thread desktop, with history still filling and optional per-process network monitoring off. See the [performance history](PERFORMANCE-HISTORY.md#readme-refresh-profile-november-9-2026) for the conditions and the [developer guide](DEVELOPMENT.md#performance) to measure your own system.

## Record WinMon performance

If WinMon itself is slow or misses samples, open **File → Preferences → General → Diagnostics**, check **Record performance log**, and save. Reproduce the issue, then clear the checkbox and save to stop. Recording also stops after 30 minutes, at 8 MiB, or when WinMon exits.

Choose **Open performance logs folder** to find the four most recent local recordings. The log measures sampling, dispatcher and dashboard timings. It excludes process names, paths and endpoints.

## Updates

Installer and portable builds check GitHub for newer stable releases and offer **Update now** in the footer when a verified update is available. The footer stays at the bottom of the window however short it is, and keeps **Update now** after a cancelled or failed download so you can try again. **Update now** checks once more first, so it installs the newest release even if another was published after the offer appeared. The updater downloads the update, saves preferences, exits, and restarts at the same location. History recorded before the update is kept, so the chart and Capture mode continue after the restart; updating from 2.0.4 or earlier starts with empty history, because those versions do not save it. Preferences includes a manual check and an option to disable automatic checks. Store builds disable these controls and use Store-managed updates.

In-app updates require a release signed with the update key already trusted by your copy of WinMon. Earlier copies without the updater require a manual upgrade. See [update setup and behavior](UPDATING.md) for publishing and recovery details.

## Build from source

See the [developer guide](DEVELOPMENT.md) for SDK requirements, build commands, tests and diagnostics, or the [release guide](../packaging/RELEASING.md) to create installer and portable packages.

## A few useful details

- Diagnostic logging is always on. App logs use `%PROGRAMDATA%\WinMon\Logs\App\<Windows SID>` when provisioned, with `%LOCALAPPDATA%\WinMon\Logs` as a fallback; service logs use `%PROGRAMDATA%\WinMon\Logs\Service`. Each active app set and the shared service set retain up to 10 MiB each. Open the current app folder from **Help → About WinMon → Open logs folder**. Repeated warnings and errors are summarized during operation and shutdown. Logs record errors, startup and connectivity changes without monitored process names or network endpoints, and are never uploaded automatically. Network summaries include coverage reasons and loss counts; service logs distinguish request failures and polling-rate rejections. An unreadable process discovered without observed traffic does not by itself mark traffic incomplete; actual coverage gaps remain flagged even after rates recover.

- Disk percentages show **active time**, rather than storage space used. Network throughput measures activity on the selected Ethernet/Wi-Fi adapter.
- GPU utilization reflects the busiest engine across all GPUs in Automatic mode, or within the GPU chosen under Preferences → Monitored devices. Its gauge temperature, when supplied by the driver, belongs to that same physical adapter. GPU details show available temperature thresholds, fan RPM and power readings; unsupported fields remain unavailable. A confirmed stopped fan can read 0 RPM.
- CPU details may list **System thermal zones**. These are ACPI readings, not CPU die/package temperatures, and do not appear on the CPU gauge. The CPU **Performance limited** indicator can reflect power, firmware or thermal limits; it does not identify the cause. GPU thermal indicators require a driver-reported warning threshold.
- Built-in GPU and system thermal-zone collection needs no driver installation. In signed desktop builds, go to **Preferences → Hardware sensors**, check **Enable hardware sensors** and select **Save** to set up the optional CPU sensor service. Setup requires administrator approval and installs the official PawnIO driver if needed. If Windows requests a restart, return to Preferences afterward and enable hardware sensors again. WinMon reconnects to an installed service on launch without elevation. Use **Repair CPU temperature monitoring** or **Remove CPU sensor service…** for maintenance. Removing the service leaves PawnIO and network monitoring installed. Unsigned development builds cannot provision the service, and Store builds show the optional service as unavailable.
- CPU Details shows the temperature sensor name, source and peak for that sensor. It also shows live **CPU package power** in watts and fan speeds when available. The live CPU gauge and Details can show the last valid temperature through up to two missed updates, for less than eight seconds from the last valid reading. Recorded samples keep the same reading, so charts, History and thermal captures do not break or restart on a brief sensor miss. Recorded CPU temperatures are included in saved incidents and retained with detailed history when **Keep history across restarts** is enabled.
- With **Enable hardware sensors** on, CPU Details can show motherboard temperatures and voltages. It skips system fans reporting 0 RPM. GPU Details can show hotspot and video memory temperatures, watts, and individual fan speeds. Disk Details shows endurance used and available spare for supported NVMe drives. These additional readings appear when the device provides them.
- Use **Preferences → Hardware sensors → Expanded metrics** to select the RPM source for the CPU and GPU fan rows. GPU can use a detected motherboard fan or pump, even if CPU already uses it. WinMon remembers the GPU choice per adapter. **Automatic** uses the default CPU or GPU fan reading. A selected channel that goes offline shows a dash until readings resume. If you use an older sensor service and only see **Automatic**, use **Repair** to install the current service.
- Unavailable readings appear as a dash and leave gaps in the chart. Very short-lived processes can exit between samples; process totals may not account for all system activity.
- Systems with multiple active processor groups are currently unsupported.
- To end a process, right-click a live **Individual** row and confirm **End process**. In **Grouped** mode, confirm the list to end all current processes in that group, including idle members. Processes started after confirmation opens are not included. Unsaved work can be lost; historical, system and WinMon rows cannot be terminated through this action.
