# Native Windows comparison · December 11, 2026

Follow-up status: see the [December 12 follow-up](native-windows-followup-2026-12-12.md) and [cross-platform status index](README.md). Findings and verification below describe the original run.

WinMon saved and reopened a live CPU spike and the built CLI reproduced its selected observation in a JSON export. The Windows build passed. The full verification command exited 1 with 179 desktop test failures. Its first capture-gallery run timed out, and the isolated gallery retry passed. LnxMon ran with live Linux counters under WSLg. MacMon could be compared from the local source and documentation only.

## Environment and version drift

| App and role | Checkout and inspected commit | Starting reference → local version | SDK and runtime evidence |
| --- | --- | --- | --- |
| WinMon, repository under test and Windows baseline | `D:\Projects\WinMon`, `a7cc213e599c4f284569c093dfaf5919a0cb1345` | 6.0.3 → **6.0.3**. Manifest 6.0.3.0. Installed interactive executable also reports product 6.0.3 and file 6.0.3.0. Its source commit is unverified. The prescribed verifier rebuilt the checked-out source. | .NET 10 WPF, `global.json` 10.0.402 with latest-patch roll-forward, selected SDK **10.0.405**. |
| MacMon, macOS comparator | `D:\Projects\MacMon`, `4932851d640e78294a6f43f98ff662d018ccfe35` | 6.0.4 → **6.0.2** in the local project. The requested release and any installed remote build are unverified. | SDK pin 10.0.401; documented runtime 10.0.14. Local tests on macOS were blocked before launch. |
| LnxMon, Linux comparator | `D:\Projects\LnxMon`, `9f3d0bc2f888599f32b6a8673cb048eb47db50e2` | 6.1.0 → **6.0.0** in the local project and live dashboard. The requested 6.1.0 release is unverified. | SDK pin 10.0.402 with latest-patch roll-forward, selected bundled Linux SDK **10.0.404** and runtime 10.0.15. |

- Windows 11 Pro 26H2, build **26300.10251**, Windows x64 app. Primary display **5120 × 2160**, secondary portrait display **2160 × 3840**. Both reported 96 effective DPI (**100%**). The installed WinMon window also reported 96 DPI and was on the portrait display. Screen identifiers varied across probes; resolutions matched.
- Ubuntu **22.04.5 LTS**, x86-64, kernel **6.18.58.1-microsoft-standard-WSL2**, WSLg **1.0.79**. Avalonia used X11 on DISPLAY `:0`; its X11 root reported **7280 × 3840**. The 940 × 820 DIP default client occupies 940 × 820 pixels inside a 958 × 838 X11 capture including margins, consistent with **100%** client scale. The compositor scale and physical Linux hardware behavior were unverified.
- The Mac test host resolved and SSH recognized its saved host key at the address, then rejected noninteractive authentication. The existing remote desktop window returned no inspectable state on two attempts. Mac OS version, resolution, scale, installed app version, build and current screenshots were unverified. The macOS versions in MacMon's README and parity notes describe earlier runs.

Sources inspected include [WinMon usage and measurement guide](../APP.md), [WinMon verification and architecture](../DEVELOPMENT.md), [diagnostic scenarios](../../src/WinMon/Diagnostics), [WinMon CLI](../CLI.md), [MacMon app guide at the inspected commit](https://github.com/galenblakeman/MacMon/blob/4932851d640e78294a6f43f98ff662d018ccfe35/docs/APP.md) and [LnxMon app guide at the inspected commit](https://github.com/galenblakeman/LnxMon/blob/9f3d0bc2f888599f32b6a8673cb048eb47db50e2/docs/APP.md). The [MacMon December 4–5 parity notes](https://github.com/galenblakeman/MacMon/blob/4932851d640e78294a6f43f98ff662d018ccfe35/docs/PARITY-STATUS.md) and [LnxMon December 6–7 parity notes](https://github.com/galenblakeman/LnxMon/blob/9f3d0bc2f888599f32b6a8673cb048eb47db50e2/docs/PARITY.md) are historical evidence.

## Verification

From the WinMon root in PowerShell, outside the restricted shell for native SCM and desktop access:

```powershell
dotnet --version
./tools/Verify.ps1 -Smoke full,feature,snapshot,search,compact,services,usage,connections,capture,chart,gauges
$exe = (Resolve-Path artifacts/verify/build/bin/WinMon/release_win-x64/WinMon.exe).Path
$out = "$PWD/artifacts/native-comparison/capture-retry"
$p = Start-Process $exe -ArgumentList '--capture-smoke-output',$out -WindowStyle Hidden -Wait -PassThru
$p.ExitCode
./tools/Verify.ps1 -TestProject WinMon.Tests -TestFilter 'FullyQualifiedName~CpuAlternativeSelectionCharacterizationTests'
```

- The verifier built the app, test projects and benchmark with **0 warnings and 0 errors**. It ran all **11 test projects**. Passed **12,761**, failed **179**, skipped **45** (TRX result nodes). All 179 failures were in `WinMon.Tests` (5,890 passed, 179 failed, 1 skipped). The first failure was `AvailableZeroReadingsStillDrawAllSixMarkers`, which found no colored pixels at a marker. Other assertions included missing trend strokes and temperature traces. The run alone does not establish a defect in the live chart.
- Ten smoke modes passed. Full 266 images, feature 145, snapshot 72, search 9, Compact 115, Services 22, Usage 15, Connections 23, chart 14 and gauges 79. The Services probe enumerated **314 services**, mapped **122 hosts** and found **4 shared hosts**. Service actions executed **false**.
- `capture` initially exited 1 after **91.1 s** with `TaskCanceledException` in `CaptureExampleWindowAsync`. The isolated retry exited **0** and produced **93 PNGs**. Its summary recorded two automatic capture reports, successful shutdown waiting for report output, and zero reported Settings overflow for the checked full-size Dark and Light pages. The full verifier report was **23 steps passed, 2 failed**, exit **1**. TRX and smoke outputs are in ignored `artifacts/verify/20261211-195949-969-desktop/`; retry outputs are in ignored `artifacts/native-comparison/capture-retry/`.
- The isolated rerun of `CpuAlternativeSelectionCharacterizationTests` exited **0** with **24 passed, 0 failed, 0 skipped**, including the first raster failure from the full run. Its TRX is in ignored `artifacts/verify/20261211-210044-941-desktop/`. The other failed test classes and the complete suite were not rerun.

From `/mnt/d/Projects/LnxMon` under Ubuntu WSL2:

```bash
export PATH="$PWD/artifacts/dotnet-linux:$PATH"
dotnet --version
dotnet restore LnxMon.slnx --locked-mode -m:1
dotnet build LnxMon.slnx --no-restore -m:1
dotnet test tests/MonCore.Linux.Tests/MonCore.Linux.Tests.csproj --no-restore
dotnet run --project src/LnxMon --no-restore
export XDG_CONFIG_HOME=$(mktemp -d)
export XDG_STATE_HOME=$(mktemp -d)
export LD_LIBRARY_PATH="$PWD/artifacts/gui-libs/usr/lib/x86_64-linux-gnu"
dotnet src/LnxMon/bin/Debug/net10.0/LnxMon.dll
```

- Locked restore and build exited **0**, with **0 warnings and 0 errors**. The first test invocation acquired a trailing carriage return from its PowerShell-written shell wrapper and returned MSB1001. With LF line endings, the same test command exited **0** with **46 passed, 0 failed, 0 skipped**.
- The first desktop launch, with isolated XDG directories, failed to load `libICE.so.6`. Reusing the existing extracted X11 libraries via `LD_LIBRARY_PATH` let the built DLL open a live dashboard. The X11 client pixels came from `XGetImage` in WSLg. A separate physical Linux desktop and graphics drivers were outside this run.
- MacMon's prescribed sequence is `bash tools/bootstrap-shared.sh`, `bash tools/verify.sh --smoke`, then `dotnet run --project src/MacMon -c Release --no-build`. Those commands require a reachable authenticated macOS environment and were not executed. The connection check used `ssh -o BatchMode=yes -o ConnectTimeout=5 -o StrictHostKeyChecking=yes`.

## Capture index

The Windows live JPEGs contain native desktop window chrome. Smoke PNGs come from the running repository build's diagnostic WPF render path at a specified raster scale. The data column identifies live readings and injected fixtures. Raster scale simulations do not certify system DPI transitions. Language is **English** in every listed capture. LnxMon's locale was `C.UTF-8`.

Device sets in the table: **W** = volumes C: and D:, Ethernet 6, whatever GPU the installed window sampled (model unverified). **V** = C:, no secondary volume, Ethernet 6, Microsoft Basic Render Driver in the full-smoke native resource record. **F** = devices shown in the fixture, usually C:, optional D:, illustrative Ethernet and GPU; unlabelled model/adapter selections are unverified. **L** = default Linux disk slots (device names unshown), default network choice (interface unshown) and unavailable GPU. Settings captures show the illustrative chart preview only.

| Capture | Size in pixels | Theme / capture scale | Devices and data |
| --- | --- | --- | --- |
| [Full dashboard, grouped live](assets/native-windows-2026-12-11/win-live-dashboard-dark.jpg) | 1289 × 861 | Dark / 100% display | W, native live |
| [Full dashboard, live diagnostics](assets/native-windows-2026-12-11/smoke-dashboard-light.png) | 1000 × 840 | Light / 100% render | V, native live |
| [Narrow dashboard, live and focused Search](assets/native-windows-2026-12-11/smoke-narrow-live-dark.png) | 836 × 840 | Dark / 100% render | V, native live |
| [Narrow dashboard, automatic capture layout](assets/native-windows-2026-12-11/smoke-dashboard-narrow-dark.png) | 836 × 950 | Dark / 100% render | F, illustrative |
| [Narrow dashboard and Startup](assets/native-windows-2026-12-11/smoke-dashboard-narrow-light.png) | 836 × 800 | Light / 100% render | V, live gauges and illustrative Startup |
| [Compact](assets/native-windows-2026-12-11/smoke-compact-dark.png) | 1000 × 156 | Dark / 100% render | F, illustrative peak readings |
| [Compact](assets/native-windows-2026-12-11/smoke-compact-light.png) | 836 × 156 | Light / 100% render | F, illustrative peak readings |
| [Processes, individual](assets/native-windows-2026-12-11/smoke-processes-individual-dark.png) | 836 × 840 | Dark / 100% render | V, native live |
| [Processes, grouped and sorted by Threads](assets/native-windows-2026-12-11/smoke-processes-grouped-dark.png) | 836 × 840 | Dark / 100% render | V, native live |
| [Processes, pinned](assets/native-windows-2026-12-11/fixture-processes-pinned-dark.png) | 1254 × 1254 | Dark / 125.4% render of 1000 × 1000 DIPs | F, illustrative |
| [Processes, pinned](assets/native-windows-2026-12-11/fixture-processes-pinned-light.png) | 1254 × 1254 | Light / 125.4% render of 1000 × 1000 DIPs | F, illustrative |
| [Services, native enumeration](assets/native-windows-2026-12-11/smoke-services-native.png) | 1200 × 950 | Dark / 100% render | C: shown, other selections unverified; native live |
| [Services, grouped hosts](assets/native-windows-2026-12-11/smoke-services-dark.png) | 1200 × 950 | Dark / 100% render | F, illustrative |
| [Services, grouped hosts](assets/native-windows-2026-12-11/smoke-services-light.png) | 1200 × 950 | Light / 100% render | F, illustrative |
| [Startup](assets/native-windows-2026-12-11/fixture-startup-dark.png) | 1000 × 800 | Dark / 100% render | V, live gauges and illustrative Startup |
| [Connections, ranked live](assets/native-windows-2026-12-11/win-live-connections-dark.jpg) | 1289 × 861 | Dark / 100% display | W, native live |
| [Connections, controlled owners](assets/native-windows-2026-12-11/smoke-connections-dark.png) | 1200 × 950 | Dark / 100% render | F, fixture chart and controlled socket scenarios |
| [Connections, controlled owners](assets/native-windows-2026-12-11/smoke-connections-light.png) | 1200 × 950 | Light / 100% render | F, fixture chart and controlled socket scenarios |
| [Connections, unavailable rates](assets/native-windows-2026-12-11/fixture-connections-unavailable.png) | 1200 × 950 | Light / 100% render | F, illustrative |
| [Usage](assets/native-windows-2026-12-11/smoke-usage-dark.png) | 1200 × 950 | Dark / 100% render | F, illustrative elapsed usage |
| [Usage](assets/native-windows-2026-12-11/smoke-usage-light.png) | 1200 × 950 | Light / 100% render | F, illustrative elapsed usage |
| [History, compare periods](assets/native-windows-2026-12-11/win-live-history-compare-dark.jpg) | 986 × 753 | Dark / 100% display | W, frozen native observations |
| [History, selected moment](assets/native-windows-2026-12-11/win-live-history-selected-dark.jpg) | 986 × 753 | Dark / 100% display | W, frozen native observations |
| [History, reopened incident](assets/native-windows-2026-12-11/win-live-history-reopened-dark.jpg) | 986 × 753 | Dark / 100% display | W, saved native observations |
| [History, focused selected row](assets/native-windows-2026-12-11/fixture-history-light.png) | 960 × 697 content | Light / 100% render | F, illustrative |
| [Preferences, Appearance](assets/native-windows-2026-12-11/smoke-preferences-dark.png) | 764 × 729 content | Dark / 100% render | F, illustrative chart preview |
| [Preferences, Appearance](assets/native-windows-2026-12-11/smoke-preferences-light.png) | 764 × 729 content | Light / 100% render | F, illustrative chart preview |
| [Network Focus axes](assets/native-windows-2026-12-11/fixture-network-focus.png) | 836 × 820 | Dark / 100% render | F, illustrative |
| [Connections, Tab focus](assets/native-windows-2026-12-11/win-live-keyboard-focus-dark.jpg) | 1289 × 861 | Dark / 100% display | W, native live |
| [LnxMon full dashboard](assets/native-windows-2026-12-11/linux-wslg-dashboard.png) | 958 × 838 including X11 margins | Light / 100% inferred client scale | L, live WSL2 Linux counters |

## Investigation

1. Pressed **F7** in the installed WinMon during native builds. History froze 3,600 observations while the main window kept sampling. At the selected CPU peak (**20:00:09 local**, December 11), total CPU was **100.0%**. The Selected moment table attributed **71.4%** to compiler `csc` PID 34520. Compare periods reported **26.9% / 41.4% / 5.8%** for that process across its before/during/after readable observations. A separate active process, Remote Desktop Manager PID 2164, showed **16.5% CPU** and **1.9 MB/s** in the selected instant. The compiler was observed during the build; no process control was invoked.
2. Saved the selected moment with the **±30 seconds** option to the ignored `artifacts` folder. Reopened the same file via **Open incident…**. History restored the selected time and compiler row and showed **60 observations**, from **19:59:40 to 20:00:39**. The bundle was **2,172,843 bytes** with SHA-256 `A51D4E7E867C77735BE7053D7D360036BB1BA3710016BE5E70CB8E17304ECF19`.
3. Checked the same Remote Desktop Manager PID in live **Connections**. It ranked at roughly **440 KB/s receive**, with two TCP endpoints listed in its aggregate. That was a later live reading. The screenshots and export establish temporal and process context; they do not establish that network activity caused the compiler peak.
4. Exported from the reopened file using the built WinMon CLI. Exit code **0**. Parsed the **9,106-byte** JSON result and checked its time, 60-observation count, 100% resource value and 71.419% first contributor. The incident and JSON stay in ignored artifacts because they contain live process information. The desktop CSV save path was not completed.

```powershell
$cli = (Resolve-Path artifacts/verify/build/bin/WinMon.Cli/release_win-x64/WinMon.Cli.exe).Path
& $cli incident inspect artifacts/WinMon-20261211-200208.wmincident --metric Cpu --peak --format json |
    Set-Content -Encoding utf8 artifacts/native-comparison/incident-cpu-peak.json
```

## Feature comparison by task

**Present** means the inspected version implements the task. **Partial** means its scope or available measurements cover only part of the task. **Unavailable** means the requested capability is absent from the inspected desktop path or the measured environment, as specified. **Intentionally platform specific** covers distinct native concepts. Evidence tags **N** (native live observation), **S** (Windows smoke or fixture), **C** (current source and guide) and **H** (historical verification) are independent of feature status.

| Task and measurement | WinMon 6.0.3 | MacMon 6.0.2 source | LnxMon 6.0.0 |
| --- | --- | --- | --- |
| Compare resources at one moment | **Present** · N/S/C. CPU percentage of machine capacity, physical RAM and separate commit ratio, selected Windows volume active time, selected interface rates and eligible GPU engine utilization. | **Present** · C/H. Machine CPU, physical memory and pressure, whole-disk estimated I/O activity, selected-interface decimal byte rates and device-wide GPU. Unified memory cannot stand in for Windows commit or dedicated VRAM ratios. | **Present** · N/C. Machine CPU, `MemTotal − MemAvailable`, diskstats activity and selected-interface bytes. GPU **Unavailable** on this WSL2 run. |
| Keep a small live monitor and tune appearance | **Present** · S/C. Full/Compact round trip, gauge styles, palettes and separate restored dimensions. | **Present** · C/H. Compact, separate sizes, menu-bar controls and appearance. | **Present** · C/H. Compact, collapsible panels and palette import. Native evidence here covers Full only. |
| Find the process responsible and retain it in the view | **Present** · N/S/C. Task ranking, individual or grouped, app-only, pins, history, CPU relative to machine capacity. Resident bytes can overlap across grouped members. | **Present** · C/H. Exact executable grouping, bundle filter and pins. Process GPU uses driver time across reporting devices, can exceed 100%, and grouped GPU uses the busiest member. | **Present** · N for individual, C/H for grouping and pinning. Exact readable executable paths, lifetime-aware pins. Driver-dependent engine accounting can exceed 100%. |
| Inspect background work and its ownership | **Intentionally platform specific** · S/C. SCM service state and PID attribution; shared service hosts and inclusive workers need different interpretation from direct process counters. | **Intentionally platform specific** · C/H. launchd jobs visible in the active bootstrap context; direct process plus optional worker aggregation. | **Intentionally platform specific** · C/H. System/user systemd units and pending jobs. Direct verified main PID accounting. |
| Explain what starts at login or boot | **Intentionally platform specific** · S/C. Windows startup sources and observed startup load where matching evidence exists. | **Intentionally platform specific** · C/H. macOS login/background item inventory subject to visibility and attribution limits. | **Intentionally platform specific** · C/H. XDG autostart and systemd unit enablement; cron and arbitrary login scripts outside scope. |
| Attribute network activity to an application | **Present** · N/S/C for observed TCP/UDP endpoints and optional ETW rates. Endpoint ownership and measured traffic are independent; gaps and delayed rate coverage matter. | **Present** · C/H for observed endpoints and opt-in process traffic; recorded rates and access depend on native observations. | **Partial** · C/H. Observed TCP socket deltas require matched owners and continuity, with known short-lived socket gaps. UDP endpoint visibility provides no UDP byte attribution. |
| Total consumption across a period | **Present** · S/C. Usage accounts for observed CPU time and I/O by executable, with recorded period and coverage. | **Present** · C/H. CPU time and I/O by executable; Usage GPU % is share of observed GPU time, a different denominator from the process list. | **Present** · C/H. CPU time, I/O and available GPU time by executable; up to 35 local calendar days in the daily archive. |
| Select a sample, persist it and return later | **Present** · N/S/C. Detailed History, before/during/after contributors, explicit save/open, and 24-hour/7-day aggregates. | **Present** · C/H. Detailed History, saved incidents, comparison and longer trends with native events where available. | **Present** · C/H. Selected-moment process details, incident save/open, trends and a same-boot rolling checkpoint. |
| Configure automatic evidence | **Present** · S/C. System and scoped triggers, bounded pre/post incident observations, report output. | **Present** · C/H. Threshold rules with retained evidence. Native event permissions and coverage apply independently. | **Partial** · C/H. System resource rules and bounded retention; sibling app/service-targeted capture workflows are outside the inspected rule scope. |
| Export shareable evidence | **Present** · N/C for CLI JSON, S/C for desktop CSV dialog/scope. Endpoint rows are stripped from saved incident files. | **Present** · C/H. Desktop CSV, saved incident and CLI reports. Export scope varies by tab. | **Present** · C/H. CSV resources/processes, scoped Usage and optional stored endpoint observations where available. |
| Identify native event causes or run Windows-specific tools | **Intentionally platform specific** · S/C. Windows event log, WER and ETW disk attribution. | **Intentionally platform specific** · C/H. Unified-log and crash evidence subject to OS access and coverage. Windows SCM/ETW/WER **Unavailable**. | **Intentionally platform specific** · C. Journal-backed crash and watchdog tools in headless hosts; Windows SCM/ETW/WER **Unavailable**. |

## Ranked findings

| Rank and severity | Reproduction, expected and actual | Screenshot |
| --- | --- | --- |
| **1 · Medium · WinMon truncates interpretation and device metrics in History** | On an English 100% desktop, open F7 with a full live recording and choose **Selected moment** at the observed 986-pixel window width. **Expected:** the missing-data caveat and the complete device metrics can be read in the view. **Actual:** the coverage sentence ends in “unavailabl...” and the second summary line ends at “Disk (C:...”. The contributor table remains usable. The screenshot establishes clipped inline text; access via an alternate affordance was unverified. | [Selected moment](assets/native-windows-2026-12-11/win-live-history-selected-dark.jpg) |
| **2 · Medium · Saved History labels the right edge “Now”** | Save a window around a selected peak, wait beyond its last retained timestamp and reopen the file. **Expected:** the right edge identifies the recording end or uses an offset relative to it. **Actual:** WinMon labels it “Now,” despite the opened-incident banner and frozen interval ending at 20:00:39. The selected timestamp and CSV/JSON interpretation must use the recorded time. | [Reopened incident](assets/native-windows-2026-12-11/win-live-history-reopened-dark.jpg) |
| **3 · Low · LnxMon collapse buttons render without visible marks in Light WSLg** | Launch the default fresh dashboard under X11 in WSLg with Light appearance. Inspect the right edge of the chart and activity headers. **Expected:** the controls show visible indicators for their action, like the lower action drawer. **Actual:** both small buttons have boundaries but appear empty, while adjacent icons and the drawer chevron are visible. Source defines named chart and activity toggle buttons. Activation and other render backends were unverified. | [Live LnxMon dashboard](assets/native-windows-2026-12-11/linux-wslg-dashboard.png) |
| **4 · Low · Narrow WinMon crowds the I/O and Threads headings** | At 836 DIPs and default text scale, open grouped Processes and sort by Threads. **Expected:** adjacent column headings remain visually distinct and long process names have an overflow treatment. **Actual:** I/O sits almost flush against Threads. Numeric values remain aligned, long names shorten with ellipses, and Search retains its visible focus outline. Complete keyboard access to overflow names was unverified. | [Grouped and sorted by Threads](assets/native-windows-2026-12-11/smoke-processes-grouped-dark.png) · [Live narrow diagnostic](assets/native-windows-2026-12-11/smoke-narrow-live-dark.png) |
| **5 · Pass · Chart scales and missing values are distinguishable in sampled views** | Open WinMon CPU Focus, then History, and compare LnxMon Overlay. **Expected:** percentage axes and rate scales have independent units, and unavailable metrics remain visibly distinct from zero. **Actual:** CPU uses a 0–100% axis. WinMon History labels network 0–10 MB/s for the longer view and 0–5 MB/s for the incident. LnxMon shows 100 KiB/s for the overlay, a dash and “Unavailable” for GPU, and 0 B/s for the idle network. WinMon Connections' unavailable fixture shows dashes. This checks labels and states; collector accuracy was outside scope. | [WinMon History](assets/native-windows-2026-12-11/win-live-history-compare-dark.jpg) · [LnxMon Overlay](assets/native-windows-2026-12-11/linux-wslg-dashboard.png) · [Unavailable rates fixture](assets/native-windows-2026-12-11/fixture-connections-unavailable.png) |
| **6 · Pass · Visible keyboard focus on one live transition** | Use F7 to reach History. In the dashboard, click Connections and press Tab once. **Expected:** the active input has a visible focus cue. **Actual:** focus moves to the activity list limit, with a green outline and tooltip. The full traversal, reverse traversal, popups, screen readers and cross-theme keyboard contrast were unverified. | [Native keyboard focus](assets/native-windows-2026-12-11/win-live-keyboard-focus-dark.jpg) · [Light fixture selected row](assets/native-windows-2026-12-11/fixture-history-light.png) |

## Remaining verification gaps

- macOS native verification, screenshots and investigation remain open. Linux evidence here covers the native collectors and one live X11/WSLg dashboard, with the other Linux surfaces assessed from current code and older acceptance notes.
- The Windows light-theme and secondary-tab gallery relies partly on diagnostic rendering and fixture data. A live light-theme reopened incident, a native Startup inventory capture, same-state light shots of both process modes, and all-tab keyboard navigation were unverified. Compact's live switch and restore were checked by its smoke runner; the included themed strips use illustrative data. Actual mixed-DPI movement at 150% and 200%, and physical sensor/GPU measurement accuracy were outside this run.
- No live service or process actions were invoked. Triggered automatic captures in the gallery used isolated diagnostic inputs. The Store variant and performance/stress modes were outside the comparison. The original full Windows verifier still has a failing desktop suite, even with the successful standalone capture retry.
