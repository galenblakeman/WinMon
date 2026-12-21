# Shared CLI and MCP libraries

Status: WinMon shared-library milestone complete, with the installer lifecycle and macOS environment limits listed below. This note reconciles the December 5, 2026 MacMon proposal with the current WinMon checkout. It is the implementation record for this milestone; the MacMon checkout is outside this work.

## Contract and boundaries

The result is three portable `net10.0` packages: `MonCore.Headless` owns process-local sampling and transport-neutral queries, `MonCore.Terminal` owns reusable command and terminal behavior, and `MonCore.Mcp` owns common MCP response models, schema policy and budgeting. `MonCore` remains a portable leaf. WinMon.Cli and WinMon.Mcp compose Windows collectors, traffic, hardware, archive locations, update and installer behavior. Mac providers and hosts are a later task. No GUI IPC or daemon is introduced.

The current repository differs from the proposal's inspected revision: `MonCore` already has explicit `ProcessIdentityPolicy.ExactPaths`, `ProcessLifetimeDomain`, `CollectorCapabilities`, and identity-aware usage/ranking. MCP has additional archive, incident, diagnosis, history, health and capture tools. CLI has recording, settings, traffic and native setup commands. The extraction must preserve these current contracts as well as those listed in the original design.

The shared runtime accepts an `IFrameSource` factory and a required `ProcessIdentityPolicy`. Its optional `IHeadlessTraffic` contract carries a source-provided snapshot and status. It leaves the 1 Hz sampling engine in `MonitorSession`, and preserves two-publication warm-up, a two-second freshness boundary, five-second current wait, a 120-publication buffer, and a 30-second idle deadline. Leases hold collection for each request; cancellation of one waiter does not cancel another. `SamplingOwner` composes the Windows collector and traffic client around this runtime, preserving the MCP host registration and internal test seam. `HeadlessReportRunner` owns ordered bounded report drains; `HeadlessWatchRuntime` owns interactive sampling and optional traffic lifecycle; `HeadlessCapture` owns baseline and bounded activity captures.

`HeadlessQueries` centralizes process ranking/filtering, lifetime-pinned details and connections, live Usage, and performance-history selection. The ranking operation requires the identity policy and returns observation metadata, selected processes and truncation. Windows passes `ProcessIdentityPolicy.Windows`; a future Mac composition can pass `ExactPaths`. `HeadlessPerformanceObserver` consumes every retained publication for a bounded observation and keeps a process pinned to its full lifetime identity. `MonCore.Terminal` owns rows, tables, safe text, parser actions, common rendering, selection navigation, chart primitives and the live terminal loop; Windows supplies command descriptions, localized strings, tab content and product commands. `MonCore.Mcp` owns the common diagnostic response, observation models, freshness/disclosure gate, sanitization and complete-result 256 KiB budget; WinMon retains platform-specific tool declarations, validation, DTO projections and data-specific trimming.

Network-triggered captures acquire a sampling lease before enabling traffic. Runtime teardown releases the current provider and resets sampling even if a worker fails. A late frame can remain in the retained window while waits for future frames stay canceled after shutdown. The report runner observes collector and traffic faults while draining, and each interactive traffic subscription has its own cancellation token. Saved incident reads pass cancellation through decompression and validation. Connection reports resolve returned owner identities in at most one pass over the process list, and a trend summarizes only buckets within its actual duration.

`NetworkConnection.LifetimeDomain` defaults to `WindowsFileTime` to preserve existing Windows source and serialized data. Connection ownership and MCP projection now join on PID, start token and domain. Opaque tokens remain strings in MCP. The portable connection model is ready to carry Unix-domain observations without guessing token units. `CapturedFrame.ObservedNetwork` now carries already-accounted source traffic directly through `MonitorSession`, preserving its rates and owner metadata without applying Windows `ProcessNetworkSession`; current Windows hosts still use their service path.

## Decisions and departures

- The Windows traffic adapter and collector, hardware and crash providers live in `MonCore.Windows`. Committed Usage and saved-incident readers live in Headless and use existing archive parsers without writer ownership. Provider interfaces for platform activity leave Windows services distinct from future Mac jobs.
- MCP tool attributes remain in WinMon.Mcp because the expanded current tool set contains Windows-specific schemas, descriptions and status/disclosure behavior. Common response and observation types, the freshness gate, complete-result budget, sampling and transport-neutral queries are reusable; Mac hosts can declare their own supported tool set without inheriting Windows services or incident advice. This is a deliberate narrower declaration boundary than the proposal's shared tool catalog.
- Windows CLI and MCP retain linked desktop resource and update source only in the Windows host projects. Portable packages have no desktop compilation links. Localized text enters Terminal parser helpers as arguments; the Windows hosts retain product registration and native setup commands.
- WinMon product metadata is 6.0.2. The packages use `MonCore` `3.4.1-macos.4` and shared `0.1.0-preview.4` versions to identify these contents. They are local handoff artifacts, not a claim of Mac host readiness.

## WinMon milestone implementation

1. CLI bounded reports, snapshot/activity captures and interactive watch use shared Headless ownership. MCP `sample_performance` uses the shared ordered observer and weighted aggregator.
2. Typed observation queries and small provider contracts cover current processes, connections, Usage, history, hardware, archive, saved incident and platform activity. Windows services and native integrations remain in Windows composition.
3. Terminal parser actions, table/chart rendering, navigation and bounded live input/render/restoration are reusable. Windows still registers its own commands and supplies strings.
4. Portable projects have no desktop source links or native adapter references; portable lifecycle/query/transport tests run on Windows. Native macOS execution belongs to the later Mac integration milestone and is not claimed here.
5. The Windows verification, smokes, package consumption and before/after measurements are recorded below with any environment limits.

## Package and API handoff

The current terminal project references `MonCore` directly for its monitoring models. The versioned archives and dependency graph below describe the earlier preview handoff. Since December 2026 the committed feed and consumer under `packaging/shared-cli-mcp/` are gone: `tools/New-SharedMonCorePackages.ps1` packs all four packages into `handoff/shared-moncore/<version>/`, and every package takes its version from `SharedMonCoreVersion`. The same change removed `IHeadlessCollectorProvider.Capabilities` and the committed Usage and saved-incident provider readers (hosts call `UsageArchive.LoadAsync` and `IncidentRecording.Load` directly), and added the shared `IncidentCollector`, `HeadlessRuntime.ReadFramesAsync` and `HeadlessQueries.GetUsage(apps, …)`.

The four versioned packages were committed under `packaging/shared-cli-mcp/feed/` and mirrored in the local build output at `artifacts/shared-cli-mcp/0.1.0-preview.4/`:

| Package | Version | Direct dependencies | Current public entry points |
| --- | --- | --- | --- |
| MonCore | 3.4.1-macos.4 | none | Portable monitoring models and algorithms; `NetworkConnection.LifetimeDomain`, `CapturedFrame.ObservedNetwork` |
| MonCore.Headless | 0.1.0-preview.4 | MonCore 3.4.1-macos.4 | `HeadlessRuntime`, `HeadlessReportRunner`, `HeadlessWatchRuntime`, `HeadlessCapture`, `HeadlessPerformanceObserver`, `HeadlessQueries`, provider contracts and committed archive readers |
| MonCore.Terminal | 0.1.0-preview.4 | MonCore.Headless 0.1.0-preview.4; Spectre.Console 0.57.2; System.CommandLine 2.0.15 | `TerminalRow`, `TerminalTable`, `TerminalText`, `TerminalCommandSupport`, `TerminalTableRenderer`, `TerminalNavigation`, `TerminalChartPrimitives`, `TerminalLiveLoop` |
| MonCore.Mcp | 0.1.0-preview.4 | MonCore.Headless 0.1.0-preview.4; ModelContextProtocol 2.4.0 | `DiagnosticResponse`, `ProcessIdentity`, `ProcessMetrics`, `SystemMetrics`, `McpObservationEnvelope`, `McpText`, `McpResponseBudget.Fit` |

The current source-level API for a consumer is:

```csharp
await using var runtime = new HeadlessRuntime(createSource, ProcessIdentityPolicy.ExactPaths,
    createTraffic: optionalTrafficFactory);
await using var lease = await runtime.AcquireAsync(cancellationToken);
var current = await runtime.CurrentAsync(cancellationToken); // warm current publication
PublishedFrame[] window = runtime.ReadAfter(lastSequence);
ProcessQueryResult processes = HeadlessQueries.ListProcesses(
    window.Select(publication => publication.Frame.Sample).ToArray(),
    sort, filter, limit, ProcessIdentityPolicy.ExactPaths);
if (current is not null)
{
    var observation = await HeadlessPerformanceObserver.ObserveAsync(runtime, current,
        process: null, durationSeconds: 10, outputIntervalSeconds: 1,
        cancellationToken: cancellationToken);
}
```

The `createSource` delegate returns a new `IFrameSource` for each collector restart. `createTraffic` is optional and returns an `IHeadlessTraffic`; its `Sample` supplies a session ID, snapshot and platform-defined status string. `HeadlessQueries.ListProcesses` returns selected `ProcessUsage` rows, observation time, interval, gap, unavailable count and truncation. `GetProcessDetails` and `GetConnections` use complete lifetime identity; `GetUsage` filters public names; `ReadPerformanceHistory` keeps target identity. `HeadlessPerformanceObserver` takes an already acquired runtime and initial publication and returns weighted metrics, trend, errors, target changes and status. `TerminalCommandSupport` takes host descriptions and error formatting; `TerminalLiveLoop` takes host callbacks for state and rendering. `McpResponseBudget.Fit<T>` accepts a response, typed trimming and error delegates, and JSON options. The Mac composition must supply `ExactPaths`, Mac collectors and capabilities, hardware/usage/job providers, host-specific storage, strings and supported MCP tools. Do not reuse Windows service/job status strings or incident advice.

SHA-256 package hashes, in table order: `A219068443D340BC65FB8AE4074428CA1C4E76F6BA18044EF73C655341F0FF2C`, `A9F138D857337DDEFF13A4DD22A07E8E5E6E0543488133DA8B79457768666D7B`, `A532A8AF86A972C5A72AE9EB7988B812579DED9659BF637221FBA06B1D38855F`, `DA8504BDDB8F610A62AD289DB34E1C918559BD468CB1EA477184B5C41E50A3F1`. The MonCore DLL matches preview.3 byte-for-byte; its repacked archive has a different package hash, so consumers must use the lock and feed delivered here together.

The tracked consumer and `packages.lock.json` were in `packaging/shared-cli-mcp/consumer/` until December 2026. Restore it with `--locked-mode` against `packaging/shared-cli-mcp/feed/` and the pinned transitive packages already in the NuGet cache. Repacking a version can change its archive hash, so regenerate the lock deliberately with `--force-evaluate` when producing a new feed. A later Mac task must update its own lock deliberately and validate on macOS; no Mac checkout was modified here.

From the WinMon root, pack the four projects in table order using `dotnet pack src/<Package>/<Package>.csproj -c Release -m:1 -p:UseSharedCompilation=false -o artifacts/shared-cli-mcp/0.1.0-preview.4`, then copy the checked archives into `packaging/shared-cli-mcp/feed/` for handoff. Set `$feed = (Resolve-Path packaging/shared-cli-mcp/feed).Path`, restore the tracked consumer with `dotnet restore packaging/shared-cli-mcp/consumer/Consumer.csproj --locked-mode --source $feed -m:1 -p:UseSharedCompilation=false`, then run it with `dotnet run --project packaging/shared-cli-mcp/consumer/Consumer.csproj --no-restore -c Release -m:1 -p:UseSharedCompilation=false`. The consumer uses the pinned package graph rather than project references.

## Verification record

### Earlier partial preview

- Before extraction: `./tools/Verify.ps1 -TestProject WinMon.Mcp.Tests -TestScope Unit` passed 1,230 tests.
- After runtime extraction: the same MCP unit selection passed 1,230 tests. After the budget extraction, a focused null-response contract test caught a changed exception; the shared helper was corrected and that test passed.
- After terminal primitive extraction: WinMon.Cli.Tests unit selection passed 1,460 tests.
- Portable Headless tests passed eight tests on Windows, including policy requirement, serialized collection, cancellation, idle restart, bounded retention, exact-path grouping, terminal sanitization, MCP result budget and assembly boundaries. Windows-domain/Unix-domain connection, MCP projection and source-owned traffic fixtures passed separately.
- Four local packages were packed for preview.3, and a `net10.0` consumer restored in locked mode from that local feed and ran. NuGet advisory feeds were unavailable during local restore; package auditing was disabled for these local runs. No macOS execution has occurred.
- After the WinMon 6.0.1 product version bump, unrestricted `./tools/Verify.ps1` passed the solution and benchmark builds and all 14 verification steps: 12,888 tests executed, zero failures. The shared package version changes were made after this desktop build; they change package metadata, not source behavior. The restricted run failed native Windows tests because the sandbox denied event-log, pipe, registry and hotkey access.
- Published CLI `snapshot --format json` returned schema 1, ten processes and a non-gap observation; `hardware --format json` returned schema 1 and status `ok`. MCP stdio passed initialization, discovery, snapshot, diagnosis and shutdown. MCP package validation passed from a source-free path with spaces and a missing child `DOTNET_ROOT`; its SDK integration test executed once and passed after the stale filter in `Test-McpPackage.ps1` was corrected.
- The whole-server MCP performance test passed for unchanged `HEAD` and the current published host. Its 40 paced snapshot calls had 1.770 ms and 1.807 ms median latency, mean one-second allocation rates were 329 and 333 KB/s, and retained GC heap was 9.32 and 9.03 MB, respectively. A focused synthetic CLI snapshot projection measured 0.329 and 0.285 ms median time and 270,993 and 271,305 bytes per report. See [performance history](../PERFORMANCE-HISTORY.md). These single pairs show no clear regression but do not cover CLI watch or desktop UI.
- After the preview.3 package version bump, unrestricted `./tools/Verify.ps1 -Store` passed the Store-variant solution and benchmark builds and all 14 verification steps: 12,710 tests executed, zero failures. Installer smoke requires an installer and clean Windows VM, which were unavailable here. These were the partial-preview results, before the remaining extraction.

### Completed extraction

- Focused Windows characterization: CLI 1,583 tests, MCP 1,363 tests after the portable performance-aggregation tests moved, and a 173-case MCP performance/diagnostics selection passed. The portable Headless suite passed 39 tests, including lifecycle ownership, identities, disclosure, CLI/MCP metric equivalence, and the bounded performance observer. The focused Store CLI selection passed 1,567 tests after the final composition edit.
- The first unrestricted full desktop run during extraction passed all 14 verification steps: 12,899 tests executed, zero failures. The second passed all 14 with 12,901 tests executed, zero failures. After terminal chart and final composition changes, the final normal run passed all 14 with 12,903 tests executed, zero failures. The full Store variant passed all 14 with 12,724 tests executed, zero failures; focused Store CLI (1,567) and portable (39) selections passed after the final small edits.
- `MonCore`, `MonCore.Headless`, `MonCore.Terminal` and `MonCore.Mcp` packed into preview.4. The `net10.0` consumer restored from the local feed in locked mode and ran. The recorded lock hashes match the committed packages. `MonCore` was repacked with an identical DLL but a new archive hash; use this feed and lock together. No native macOS run was available.
- Published WinMon.Cli 6.0.2 returned `--version` 6.0.2; snapshot, hardware and connections JSON smokes returned schema 1, with ten snapshot processes and hardware status `ok`. Published MCP passed source-free path-with-spaces initialization, tool discovery, snapshot, diagnosis, shutdown, and its SDK integration test. The server child ran with a missing `DOTNET_ROOT`; this alone is not proof of a .NET-free machine.
- Interactive published CLI watch warmed and rendered native Windows service/resource data in a PTY. Pressing Q exited zero and restored the alternate screen. A separate Ctrl+C attempt also restored the screen; the PTY reported the enclosing PowerShell exit code 1, so this smoke does not assert the CLI's signal exit code. Terminal cancellation tests cover the CLI behavior in-process.
- The explicit published MCP whole-server performance test passed for the saved baseline and final host: 40 paced snapshot calls had 1.770 and 1.690 ms median latency, mean one-second allocations were 329 and 335 KB/s, and the second retained GC heap was 9.32 and 9.19 MB. The synthetic CLI snapshot projection measured 0.329 and 0.268 ms and 270,993 and 271,305 bytes per report. See [performance history](../PERFORMANCE-HISTORY.md) for CPU, throughput, idle, retained private bytes, and limitations.
- A 60-point/80-column sparkline same-process comparison, with tiered JIT disabled, measured 0.818 and 0.839 microseconds median per call before/after moving the algorithm to Terminal, with identical 1,480-byte allocations. Its small timing difference is within the run's variation; see [performance history](../PERFORMANCE-HISTORY.md).
- `tools/New-Release.ps1 -ExpectedTag v6.0.2` completed its Release build, test and unsigned local packaging stages. It produced the 6.0.2 CLI and MCP installers under `artifacts/shared-cli-mcp/release-smoke-6.0.2/`; signing and update eligibility were intentionally absent from this local build.
- CLI/MCP installer lifecycle tests require a clean Windows user profile. Both independent tools are already installed in this profile, so the scripts would reject here before installation. A Windows Sandbox probe launched but exited without writing its readiness marker; the feature-state query required elevation. Consequently, install, repair, conflict and uninstall acceptance remains outstanding for a clean VM. Published package and stdio checks passed. macOS execution is a later platform acceptance step.

## Original design relationship

This note implements the WinMon-first sequence and acceptance criteria from `../MacMon/SHARED-CLI-MCP-DESIGN.md`. The original proposal's macOS measurement semantics, archive ownership, launchd scope and native packaging constraints remain requirements for the later Mac task. The narrower shared MCP declaration boundary is explained above; Windows-specific tools and schemas remain in their host, while the common response and query machinery is packaged.
