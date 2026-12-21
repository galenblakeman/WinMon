# WinMon Ponytail Audit — December 21, 2026

## Executive summary

WinMon monitors a Windows workstation through a WPF app, a terminal CLI and an MCP server. Optional Windows services collect network, sensor and history data, and elevated setup helpers install them. The audit assumed one monitored workstation, about one sample a second in the app and services, on-demand CLI and MCP requests, and tools run by a developer.

This is the third Ponytail audit. Every finding from the first two is fixed. The [remediation record](ponytail-remediation.md) lists them, and none is repeated here. The review used HEAD `b266f2cb`. Commit `b8256d1f` landed during the review and changed three CLI files, so the WinMon.Cli line numbers refer to `b8256d1f`.

| Measure | Count |
|---|---:|
| Targets discovered | 36 (31 project files, 1 file-based app, 4 packaging targets) |
| Targets audited | 36 |
| P1 findings | 3 |
| P2 findings | 33 |
| P3 findings | 71 |
| **Total findings** | **107** |
| Candidate findings rejected on validation | 1 |

**Most significant opportunities**

1. **The Connections tab has its own copy of `ConnectionQuery`, and the two disagree** (WA-1). A process whose connection closed between polls, but whose traffic was captured, appears in the capture report, the CLI and Ask AI, but not on the tab.
2. **Real defects at trust and lifetime boundaries.**
   - A shared string pool grows for the life of the MCP server and the app (MC-1).
   - `get_rolling_usage` throws on a corrupt archive (MCP-1).
   - The elevated setup helper throws `NullReferenceException` on a null token instead of rejecting the request (NU-1).
3. **Duplicated security-sensitive code whose copies have already drifted:**
   - service identity checks (MW-1)
   - the elevated setup protocol (WA-2)
   - update download and host allow-list (WA-3)
   - service hosts and pipe servers (NS-2, NS-3)
4. **Test cost and fragility.** 56% of WinMon.Tests' runtime is spent testing the smoke harness itself (WT-1). Many test projects reach private members by string reflection although `InternalsVisibleTo` already grants access (MWT-1, NST-1, NUT-3, WT-2, WT-3, SH-3). Persistence and native tests are missing the `Integration` category (MCT-1, MWT-3).
5. **Desktop, CLI and MCP each copy the same small domain rules:** service matching, incident windows, crash names, TCP state text and the usage privacy filter (CLI-1 to CLI-4, MCP-4). MonCore already has the right homes for them.

## Project summary

| Project | P1 | P2 | P3 | Total | Status |
|---|---:|---:|---:|---:|---|
| MonCore | 1 | 1 | 4 | 6 | Audited |
| MonCore.Windows | 0 | 2 | 5 | 7 | Audited |
| MonCore.Headless | 0 | 1 | 1 | 2 | Audited |
| MonCore.Terminal | 0 | 0 | 0 | 0 | Audited |
| MonCore.Mcp | 0 | 0 | 0 | 0 | Audited (1 candidate rejected) |
| WinMon | 1 | 5 | 12 | 18 | Audited |
| WinMon.Cli | 0 | 2 | 8 | 10 | Audited |
| WinMon.Mcp | 0 | 1 | 6 | 7 | Audited |
| WinMon.NetworkService | 0 | 3 | 3 | 6 | Audited |
| WinMon.NetworkSetup | 0 | 2 | 2 | 4 | Audited |
| WinMon.SensorService | 0 | 0 | 1 | 1 | Audited |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionService | 0 | 0 | 1 | 1 | Audited |
| WinMon.CollectionSetup | 0 | 0 | 2 | 2 | Audited |
| CpuTemperatureProbe | 0 | 0 | 0 | 0 | Audited |
| TemperatureProbe (file-based app) | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkProbe | 0 | 0 | 1 | 1 | Audited |
| WinMon.Performance | 0 | 1 | 1 | 2 | Audited |
| WinMon.AppExitHost | 0 | 0 | 0 | 0 | Audited |
| Consumer | 0 | 0 | 1 | 1 | Audited |
| MonCore.Tests | 0 | 1 | 1 | 2 | Audited |
| MonCore.Windows.Tests | 0 | 3 | 1 | 4 | Audited |
| MonCore.Headless.Tests | 0 | 0 | 4 | 4 | Audited |
| WinMon.Tests | 1 | 4 | 5 | 10 | Audited |
| tests/Shared (linked sources) | 0 | 1 | 2 | 3 | Audited |
| WinMon.Cli.Tests | 0 | 1 | 0 | 1 | Audited |
| WinMon.Mcp.Tests | 0 | 1 | 1 | 2 | Audited |
| WinMon.NetworkService.Tests | 0 | 1 | 2 | 3 | Audited |
| WinMon.NetworkSetup.Tests | 0 | 2 | 2 | 4 | Audited |
| WinMon.NetworkProbe.Tests | 0 | 0 | 2 | 2 | Audited |
| WinMon.SensorService.Tests | 0 | 0 | 1 | 1 | Audited |
| WinMon.SensorSetup.Tests | 0 | 0 | 1 | 1 | Audited |
| WinMon.CollectionSetup.Tests | 0 | 1 | 0 | 1 | Audited |
| Installers (3 Inno scripts, MSIX) | 0 | 0 | 1 | 1 | Audited |
| **Total** | **3** | **33** | **71** | **107** | **36 of 36 audited** |

tests/Shared is not a project. Its files are compiled into WinMon.Tests, WinMon.Cli.Tests and WinMon.Mcp.Tests, so its findings are listed apart from those projects.

## Detailed findings by project

**Format.** Each finding gives its ID, priority and title. Below that are the location, the effort (S under 1 hour, M 1–4 hours, L more than 4 hours) and the regression risk, followed by the current code, why it is unnecessary, the recommended change and the expected benefit. Paths are relative to the repository root.

### MonCore

Portable library: sample models, `MonitorSession` sampling, history, archives, capture rules and incident analysis. It also ships as a NuGet package to MacMon and LnxMon, so its public API counts as used. **Target** `net10.0`. **Dependencies** none.

#### MC-1 · P1 · The static string pool for restored history grows for the life of the process
`src/MonCore/Monitoring/InvestigationHistory.cs:186` · Effort S · Risk Low
- **Now:** `SharedStringConverter` adds every string of up to 256 characters to a static `ConcurrentDictionary` that is never cleared. Every incident, checkpoint and investigation load goes through it: `IncidentRecording.cs:79`, `RestartHistory.cs:598`, `InvestigationHistory.Archive.cs:111`.
- **Why:** The pool is meant to share strings within one restored history, but it outlives every load. WinMon.Mcp is long-lived and loads recordings on demand (`IncidentTools.cs:66`, `IncidentComparisonTools.cs:26`, `RecordedDiagnosis.cs:163`). Flow endpoints include ephemeral ports. Strings are added before `Validate`, so a rejected file still pins its strings.
- **Fix:** Scope the pool to one deserialization, or stop adding once it holds a fixed number of entries.
- **Benefit:** Bounded memory in the app, the MCP server and CollectionService.

#### MC-2 · P2 · Five copies of gzip and bounded JSON archive I/O with different error contracts
`src/MonCore/Monitoring/ResourceTrendArchive.cs:353`, `RollingUsageArchive.cs:133`, `AppTrafficArchive.cs:128`, `IncidentRecording.cs:55`, `InvestigationHistory.Archive.cs:87` · Effort M · Risk Low–Medium
- **Now:** Each archive opens a shared-read stream, checks the size, wraps the stream in `GZipStream` and `BoundedStream`, then deserializes, and does the reverse to save.
- **Why:** The copies have drifted. `ResourceTrendArchive` and `AppTrafficArchive` wrap `JsonException` in `InvalidDataException`, but `RollingUsageArchive` does not, so every caller has to catch three exception types. One caller already misses one (MCP-1).
- **Fix:** Add one internal `GzipJson` load and save helper that reports bad data as `InvalidDataException`. Each archive keeps its own validation.
- **Benefit:** About 50 fewer lines and one error contract.

#### MC-3 · P3 · Windows-only CPU snapshot types live in the portable library
`src/MonCore/Monitoring/CpuSnapshot.cs:9`, `ICpuSnapshotProvider.cs:4`, `ProcessCpuTimes.cs:9`, `SystemCpuTimes.cs:6` · Effort S · Risk Low
- **Now:** Internal records for raw native Windows CPU counters are defined in MonCore.
- **Why:** Nothing in MonCore uses them. Their only users are MonCore.Windows, `WinMon/Ai/AiPortLookup.cs:125` and tests, all of which already have `InternalsVisibleTo` access to MonCore.Windows.
- **Fix:** Move the four files to `src/MonCore.Windows/Monitoring` without other changes.
- **Benefit:** The portable leaf carries no Windows-only types.

#### MC-4 · P3 · Sample-time arithmetic is copied across seven helpers
`src/MonCore/Monitoring/MonitorHistory.cs:85`, `ConnectionHistory.cs:96`, `ServiceTree.cs:400`, `IncidentTimeline.cs:413`, `SampleKey.cs:15`, `ConnectionTrafficTotals.cs:51` · Effort S · Risk Low
- **Now:** Four helpers compute "seconds between two samples, monotonic when possible". Three define `Moment`.
- **Why:** One clock rule is copied, and the `ConnectionTrafficTotals` copy uses a different wall-clock origin.
- **Fix:** Add one `SecondsBetween` next to `ProcessRanking.Moment` (`ProcessRanking.cs:614`) and call it from all the copies. `WinMon/Controls/CpuGraph.cs:1224` and `WinMon/MainWindow.Gauges.cs:171` can use it too.
- **Benefit:** About 25 fewer lines and one definition of the clock rule.

#### MC-5 · P3 · `ConnectionHistory.Captures` copies the whole history on every read
`src/MonCore/Monitoring/ConnectionHistory.cs:39` · Effort S · Risk Low
- **Now:** `Captures => [.. _baselines, .. _captures]` allocates up to 600 entries per read. The Connections tab reads it every tick (`MainWindow.Connections.cs:85`), then copies it again with `Where(...).ToArray()`.
- **Why:** `MonitorHistory.Samples` (`MonitorHistory.cs:36`) already caches a snapshot until the next change.
- **Fix:** Cache the snapshot the same way and drop the second copy in the window.
- **Benefit:** Two fewer capacity-sized arrays per tick.

#### MC-6 · P3 · Flow identity records are built three times per flow per network tick
`src/MonCore/Monitoring/ProcessNetworkSession.cs:113`, `:400`, `:475`, `:534` · Effort S · Risk Low–Medium
- **Now:** Each flow gets a new `ProcessNetworkFlowIdentity`, which hashes two endpoint strings, once for the current set, once for the lookup and once for the rate filter.
- **Why:** `AddFlows` already visits every flow.
- **Fix:** Build the current set in `AddFlows`, and pass each identity along with its reading to `Frame`.
- **Benefit:** About two-thirds fewer identity allocations and hashes per tick.

### MonCore.Windows

Windows adapter: native sampling, processes, services, protected service pipes and setup wire formats. Several of its files are compiled into the AOT setup helpers. **Target** `net10.0-windows`, plus `net10.0-windows10.0.17763.0` for Store builds. **Dependencies** MonCore, MonCore.Headless, System.Management 10.0.15.

#### MW-1 · P2 · `NetworkServiceIdentity` is an older and weaker copy of `ProtectedServiceIdentity`
`src/MonCore.Windows/Monitoring/NetworkServiceIdentity.cs:21` · Effort M · Risk Medium
- **Now:** The network client verifies its pipe with its own 216-line copy of the service identity check (`NetworkServiceClient.cs:38`, `:41`). The sensor client uses the generic `ProtectedServiceIdentity.Verify` (`SensorServiceClient.cs:38`).
- **Why:** The two checks perform the same steps in the same order, but the copy has no 8,192-byte cap on the configuration query (`ProtectedServiceIdentity.cs:242`).
- **Fix:** Call `ProtectedServiceIdentity` with `ProtectedServiceEndpoints.Network`, delete the copy and retarget its tests.
- **Benefit:** About 215 fewer lines, and one authentication path for both services.

#### MW-2 · P2 · SCM handle, status struct and imports are declared four times
`src/MonCore.Windows/Monitoring/ProtectedServiceIdentity.cs:221`, `NetworkServiceIdentity.cs:91`, `NetworkServiceProcess.cs:46`, `WindowsServices.cs:274` · Effort M · Risk Low–Medium
- **Now:** Each file has its own SafeHandle, `SERVICE_STATUS_PROCESS` and P/Invokes. Two of the copies read the fixed 36-byte struct with a size probe followed by `AllocHGlobal`.
- **Why:** `WindowsServices.Query` reads the same struct with one call.
- **Fix:** Add one internal native class and use the one-call status read everywhere.
- **Benefit:** About 90 fewer lines, and no heap allocation per status query.

#### MW-3 · P3 · PDH and process-handle imports are pasted into each file
`src/MonCore.Windows/Monitoring/WindowsResourceSampler.cs:510`, `MemoryPressureCounter.cs:351`, `WindowsGpuSampler.cs:589`, `WindowsGpuMemory.cs:262`, `WindowsProcessControlTarget.cs:182` · Effort M · Risk Low
- **Now:** There are four PDH query SafeHandles. `OpenProcess` and `GetProcessTimes` are each declared in 10 files, with different marshalling.
- **Why:** Every copy declares the same native signature.
- **Fix:** Add one internal `Pdh` class and one `ProcessNative` class.
- **Benefit:** About 120 fewer lines and consistent marshalling.

#### MW-4 · P3 · The terminator repeats the control target, and the priority target only forwards
`src/MonCore.Windows/Monitoring/WindowsProcessTerminator.cs:18`, `WindowsProcessPriorityTarget.cs:11`, `WindowsProcessControlTarget.cs:8` · Effort S · Risk Low
- **Now:** `NativeTarget` re-implements `WindowsProcessControlTarget.Native` with its own four imports. `WindowsProcessPriorityTarget.Open` only forwards to it.
- **Why:** The only difference is the access mask.
- **Fix:** Add a `Terminate` access value, have `Native` implement termination, and fold the forwarder into it.
- **Benefit:** About 55 fewer lines and two fewer types.

#### MW-5 · P3 · The throttled background read is implemented twice
`src/MonCore.Windows/Monitoring/WindowsResourceSampler.cs:294`, `WindowsDiskTemperature.cs:11` · Effort S · Risk Low
- **Now:** Disk space and disk temperature each have their own pending-task, next-read, discard-on-reset and maximum-age state machine.
- **Why:** The two differ only in their intervals and their read function.
- **Fix:** Add one `ThrottledRead<T>` class and use it in both places.
- **Benefit:** About 35 fewer lines and one tested state machine.

#### MW-6 · P3 · Unused protocol members and a duplicated wire limit
`src/MonCore.Windows/Monitoring/NetworkServiceProtocol.cs:13`, `:23`, `:25`; `SensorServiceProtocol.cs:15` · Effort S · Risk Low
- **Now:** Three `InstallDirectory` and `InstalledExecutable` members have no production reference. The network protocol repeats the literal message limits.
- **Why:** The repeated limits split the source of truth with `LocalServiceWire` (`LocalServiceWire.cs:21`). If one changes without the other, a snapshot that was fitted to the limit throws.
- **Fix:** Delete the unused members and alias the limits to `LocalServiceWire`.
- **Benefit:** One source of truth for the wire limits.

#### MW-7 · P3 · An enum switch that equals `ToString()`
`src/MonCore.Windows/Monitoring/WindowsHeadlessTraffic.cs:13` · Effort S · Risk Low
- **Now:** Each `NetworkTrafficState` member maps to its own name.
- **Fix:** Use `sample.State.ToString()`.
- **Benefit:** 9 fewer lines, and no table to update when the enum grows.

### MonCore.Headless

Portable sampling runtime shared by the CLI and MCP hosts. **Target** `net10.0`, packed as `6.1.1-shared.2`. **Dependencies** MonCore.

#### MH-1 · P2 · Provider contracts with no implementation, no typed consumer or an unused member
`src/MonCore.Headless/HeadlessProviders.cs:9`, `:31`, `:44`, `:62` · Effort S · Risk Medium (published API)
- **Now:** `IPlatformActivityProvider<T>` has no implementation and no use. `IUsageArchiveProvider` and `ISavedIncidentProvider<T>` each have one forwarding class, which is only ever used as `new X().ReadAsync(...)`. `IHeadlessCollectorProvider.Capabilities` is never read, and its Windows implementation builds and disposes a frame source on every read (`WindowsHeadlessProviders.cs:15`).
- **Why:** MCP already calls `IncidentRecording.Load` directly. The MacMon and LnxMon sources use none of these members; the lead checked both repositories.
- **Fix:** Delete these members and have callers use `UsageArchive.LoadAsync` and `IncidentRecording.Load`. Keep the provider interfaces that the design names as Mac seams.
- **Benefit:** About 45 fewer lines and four fewer public types.

#### MH-2 · P3 · Shared assemblies report version 0.1.0-preview.4
`src/MonCore.Headless/MonCore.Headless.csproj:9`, `src/MonCore.Terminal/MonCore.Terminal.csproj:9`, `src/MonCore.Mcp/MonCore.Mcp.csproj:9` · Effort S · Risk Low
- **Now:** The packs set `PackageVersion` 6.1.1-shared.2 (`src/SharedMonCore.Pack.props:3`), but the assemblies inside still say 0.1.0.
- **Fix:** Remove the three `<Version>` lines and set `Version` beside `PackageVersion` in the pack props.
- **Benefit:** One version source.

### MonCore.Terminal

Portable terminal formatting, charts, navigation and command helpers. **Target** `net10.0`. **Dependencies** Spectre.Console 0.57.2, System.CommandLine 2.0.15.

No supported finding. Every public type and both packages are used. The CLI's duplicate padding helper is reported as CLI-9.

### MonCore.Mcp

Portable MCP response types, text sanitizing and response budget. **Target** `net10.0`. **Dependencies** ModelContextProtocol 2.4.0.

No supported finding. One candidate was rejected: `McpObservationEnvelope` looks like a duplicate of `DiagnosticResponse`, but MacMon uses `McpObservationEnvelope.Create` (`MacMon/src/MacMon.Mcp/McpResponseProjection.cs:10`).

### WinMon

The WPF app, with 334 source files. **Target** `net10.0-windows` (Store: `net10.0-windows10.0.17763.0`). **Dependencies** MonCore, MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15, Microsoft.Diagnostics.Tracing.TraceEvent 3.2.8 (non-Store builds only).

#### WA-1 · P1 · The Connections tab re-implements `ConnectionQuery` and can list different rows
`src/WinMon/Controls/ConnectionsView.xaml.cs:348` · Effort L · Risk Medium
- **Now:** `RefreshRows` builds its own endpoint groups, network-member index, totals, sort keys and display-name tiebreak (`:422`–`:733`, `:1037`, `:1055`). The capture report, Ask AI and the CLI use `ConnectionQuery.Build` (`src/MonCore/Monitoring/ConnectionQuery.cs:78`).
- **Why:** The view groups only endpoint-table entries. `Build` also merges flow-only groups (`MergeFlowGroups`, `ConnectionQuery.cs:277`). So a process whose short-lived connection closed between polls, but whose flows were captured, is shown in the report, CLI and Ask AI but missing from the tab.
- **Fix:** Call `ConnectionQuery.Build` with options mapped from the view settings. The view keeps pins, the top limit and row publishing.
- **Benefit:** About 250 fewer lines and one ranking for all four surfaces.

#### WA-2 · P2 · The elevated setup protocol is implemented twice, and the copies have drifted
`src/WinMon/Monitoring/NetworkSetupBroker.cs:85`, `SensorSetupBroker.cs:72` · Effort M · Risk Medium
- **Now:** Both brokers run the same exchange: extract, nonce, pipe, client PID check, request, ready, verify, commit, complete, cleanup.
- **Why:** The network broker's `ExpectAsync` (`:262`) rejects a success reply that carries a `FailureMessage`. The sensor copy (`:209`) accepts it and drops the helper's detail message.
- **Fix:** Fold the sensor broker into the network broker, which is already parameterised for a second service. Keep the stricter reply check and every PID, nonce and signature check.
- **Benefit:** About 120 fewer lines and one protocol parser.

#### WA-3 · P2 · The update check and download are duplicated, and the tool copy ships unused in WinMon.exe
`src/WinMon/Updates/UpdateClient.cs:63`, `ToolUpdateCommand.cs:100` · Effort M · Risk Medium
- **Now:** The release parse, manifest and signature fetch, host allow-list (`UpdateClient.cs:241` and `ToolUpdateCommand.cs:311`), bounded read and download all appear twice. `ToolUpdateCommand.cs` also compiles into WinMon.exe, where nothing calls it. WinMon.Tests then runs its detection tests a third time (`tests/WinMon.Tests/ToolInstallationDetectionTests.cs:9`, `UpdateLocalStateTests.cs:15`).
- **Why:** Two copies of the update trust boundary have to be kept in sync by hand. `ReadPublicKey` already differs between them: one returns an empty string, the other throws.
- **Fix:** Share the HTTP, allow-list and verified-download pieces in one linked file. Exclude `ToolUpdateCommand.cs` from WinMon and drop the WinMon.Tests copies of its tests.
- **Benefit:** About 110 fewer product lines, one allow-list and 44 fewer duplicate test cases.

#### WA-4 · P2 · 74 string resource keys are never used
`src/WinMon/Resources/Strings.resx:1772` (for example `ConnectionsExpand`, `CliWatchKeys`, `StressLaunchFailed`, `SpeedTestMenu`) · Effort S · Risk Low
- **Now:** Each key is repeated in nine translations and in the generated `Strings.Designer.cs`.
- **Why:** A whole-word search of src, tests, tools and packaging (.cs, .xaml, .ps1 and .iss) finds no reference. The installer keys that `New-Release.ps1` reads were excluded from the count.
- **Fix:** Delete the keys from all ten .resx files and regenerate.
- **Benefit:** About 740 fewer translation entries.

#### WA-5 · P2 · Row context-menu and action-bar code is copied across four views
`src/WinMon/Controls/ServicesView.xaml.cs:663`, `UsageView.xaml.cs:489`, `ConnectionsView.xaml.cs:839`, `StartupAppsView.xaml.cs:209` · Effort S · Risk Low
- **Now:** The same right-click selection and menu-target logic appears four times. `ArrangeActionBar` and `OnScrollChanged` appear twice each.
- **Why:** The copies already test the pointer target and keyboard invocation in different orders.
- **Fix:** Add two static helpers beside `ActionBarMenu`.
- **Benefit:** About 80 fewer lines and one rule for keyboard-invoked menus.

#### WA-6 · P2 · Ask AI is a self-contained feature living inside MainWindow
`src/WinMon/MainWindow.AskAi.cs:20` and four sibling partial files · Effort L · Risk Medium
- **Now:** 1,929 lines, about 20% of MainWindow, hold the Ask AI conversation, history, retry, review and readings state.
- **Why:** 13 of its 15 fields are used only inside these partial files. `docs/design/STRUCTURE.md:9` names MainWindow's size as the problem.
- **Fix:** Move the state and logic into a class that owns `AskAiPanel`, following the `WindowDiagnostics` pattern.
- **Benefit:** MainWindow shrinks by about 1,900 lines.

#### WA-7 · P3 · CpuGraph scans the whole retained history on every render
`src/WinMon/Controls/CpuGraph.cs:948`, `:488`, `:772`, `:512` · Effort S · Risk Low (hot path)
- **Now:** Each series walks up to 1,800 samples to draw about 120 points. The logical-processor chart does this once per processor. The selection predicate is repeated at `:262`, `:319` and `:399`.
- **Fix:** Binary-search the first visible index once per render, compute the processor count once, and reuse `SelectionInPlot`.
- **Benefit:** About 15× fewer iterations per main-chart render at default settings.

#### WA-8 · P3 · Per-tick code re-applies unchanged resource references
`src/WinMon/Controls/MetricReadout.cs:116`, `src/WinMon/MainWindow.xaml.cs:359`, `:521`, `src/WinMon/MainWindow.Compact.cs:133` · Effort S · Risk Low
- **Now:** `SetLimitMarker` resets the resource reference every tick. Each tick also builds a new label array and a `TextRange` per compact tile.
- **Why:** The rule at `ProcessRow.cs:618` says to set a resource reference only when its key changes.
- **Fix:** Return early when the marker is unchanged, and rebuild labels only when they change.
- **Benefit:** About 10 resource re-resolutions and 7 allocations fewer per tick in compact view.

#### WA-9 · P3 · `Strings.Format` allocates an argument array on every call
`src/WinMon/Resources/Strings.cs:40` (copied in `src/WinMon.Cli/Resources.cs:14`) · Effort S · Risk Low
- **Now:** `params object?[]` is used at 1,007 call sites, several of them per row per tick.
- **Fix:** Use `params ReadOnlySpan<object?>`, which .NET 9 `string.Format` accepts.
- **Benefit:** No array allocation on any call, with no change to callers.

#### WA-10 · P3 · CpuGraph keeps a test-only member and two forwarders
`src/WinMon/Controls/CpuGraph.cs:201`, `:904`, `:910` · Effort S · Risk Low
- **Fix:** Point callers at `ProcessGraphData` and `NetworkChartScale`, and delete all three.

#### WA-11 · P3 · RepositoryUrl assembly metadata is emitted twice
`src/WinMon/WinMon.csproj:66` · Effort S · Risk Low
- **Why:** The SDK already emits it from `Directory.Build.props`, and `<Optimize>` (`:25`) is already the Release default.
- **Fix:** Delete both lines.

#### WA-12 · P3 · The network and sensor installer entry points are copied
`src/WinMon/App.xaml.cs:277`, `:327` · Effort S · Risk Low
- **Fix:** One install method that takes the change and the preference update, as `App.CollectionInstaller.cs:7` already does.
- **Benefit:** About 30 fewer lines.

#### WA-13 · P3 · Service toggle handlers in Settings are copied four times
`src/WinMon/Preferences/SettingsWindow.cs:1756`, `:1801`, `:1930`, `:1972` · Effort S · Risk Low
- **Fix:** Add one generic guard for the cancel, catch and fail pattern.
- **Benefit:** About 45 fewer lines.

#### WA-14 · P3 · The `NetworkMonitoringSettings` control is dead
`src/WinMon/Preferences/NetworkMonitoringSettings.xaml.cs:6` · Effort S · Risk Low
- **Why:** Nothing references it outside its own two files, and its constructor cannot be called from XAML.
- **Fix:** Delete both files.

#### WA-15 · P3 · `HardwareInfoReader` overrides the reader through a weak table
`src/WinMon/Monitoring/HardwareInfoReader.cs:5` · Effort S · Risk Low
- **Why:** Every override site creates the window itself, and the window already takes an optional delegate (`Controls/HardwareInfoWindow.cs:19`).
- **Fix:** Add a reader parameter to the window constructor and delete the class.
- **Benefit:** About 45 fewer lines and no global mutable table.

#### WA-16 · P3 · The diagnostic dispatch passes eight mutually exclusive booleans
`src/WinMon/Diagnostics/App.Startup.cs:61` → `src/WinMon/App.xaml.cs:347` · Effort S · Risk Low
- **Fix:** Pass the mode string and switch on it. Share one failure-report method between the three copies (`App.Startup.cs:99`, `:130`, `App.xaml.cs:405`).

#### WA-17 · P3 · Each benchmark page has its own Copy handler and chart text helper
`src/WinMon/MemorySpeedTest/MemorySpeedTestView.xaml.cs:120`, `SpeedTest/SpeedTestView.xaml.cs:240`, `Stress/StressTestView.xaml.cs:398`, `DiskSpeed/DiskSpeedTestView.xaml.cs:350` · Effort S · Risk Low
- **Fix:** Move the clipboard try/catch into `PerformanceTestPage.EnableCopy` (`PerformanceTests/PerformanceTestPage.cs:18`), and share one chart `Text()` helper.
- **Benefit:** About 35 fewer lines.

#### WA-18 · P3 · Duplicate helpers inside the `WindowDiagnostics` partial class
`src/WinMon/Diagnostics/WindowDiagnostics.cs:510`, `WindowDiagnostics.FlightRecorder.cs:34` · Effort S · Risk Low
- **Now:** A local `Descendants` function repeats the class's own static method (`WindowDiagnostics.ProcessPins.cs:270`). The PNG encode and write code is repeated.
- **Fix:** Delete the local copy and reuse the PNG writer.

### WinMon.Cli

The `winmon` terminal CLI. **Target** `net10.0-windows`. **Dependencies** MonCore.Windows, MonCore.Terminal, plus source files linked from WinMon.

#### CLI-1 · P2 · Service filtering and sorting is implemented three times, and the MCP copy has drifted
`src/WinMon.Cli/ServicesTab.cs:43`, `src/WinMon/Controls/ServicesView.xaml.cs:342`, `src/WinMon.Mcp/ActivityTools.cs:29` · Effort S–M · Risk Low–Medium
- **Now:** The CLI and desktop copies are identical, and a comment keeps them "in lockstep". The MCP copy matches only service names and has no sort tiebreak.
- **Fix:** Add a portable `ServiceQuery` in MonCore beside `UsageQuery` and call it from all three. MCP keeps its narrower filter through a parameter.
- **Benefit:** About 50 fewer lines and the same search behaviour on every surface.

#### CLI-2 · P2 · Incident collection rules are duplicated between the CLI and MCP
`src/WinMon.Cli/IncidentCommands.cs:507`, `src/WinMon.Mcp/IncidentCaptureTools.cs:97`, `IncidentWatchTools.cs:116` · Effort M · Risk Medium
- **Now:** The 30-second lead, the 15-second tail, flow stripping, the trigger and the metric mapping are written once in the CLI and again as bare literals in two MCP files.
- **Fix:** Move `IncidentCollector` and `ResourceMetric` into MonCore and have both hosts feed it frames.
- **Benefit:** About 120 fewer lines and one definition of an incident window.

#### CLI-3 · P3 · Crash projection, hex formatting and exception names are duplicated
`src/WinMon.Cli/CrashCommand.cs:80`, `:105`, `:130`; `src/WinMon.Mcp/CrashTools.cs:77`, `:91` · Effort S · Risk Low
- **Fix:** Add `CrashGroups.Hex` overloads in MonCore. Share the localized exception names with the desktop (`FlightRecorderWindow.xaml.cs:1301`), keyed on the numeric code.

#### CLI-4 · P3 · TCP state text is copied from the desktop and held in step by a test
`src/WinMon.Cli/ConnectionsTab.cs:159`, `src/WinMon/Controls/ConnectionsView.xaml.cs:1016` · Effort S · Risk Low
- **Fix:** Put the mapping in one linked file, as `TableMetricText.cs` already is, and delete `tests/Shared/ConnectionStateCharacterizationTestsBase.cs`.

#### CLI-5 · P3 · Three different ways to build a bounded integer option
`src/WinMon.Cli/CliCommand.cs:262`, `ActivityCommands.cs:40`, `ReportCommand.cs:21` · Effort S · Risk Low
- **Fix:** Give `TerminalCommandSupport.Count` (`src/MonCore.Terminal/TerminalCommandSupport.cs:16`) an optional message argument and use it everywhere.

#### CLI-6 · P3 · Two parsers for the same traffic state string
`src/WinMon.Cli/ReportSampling.cs:17`, `InteractiveMonitor.cs:152` · Effort S · Risk Low
- **Why:** `Enum.Parse` throws on an unknown state, but the interactive monitor falls back to `NotStarted`.
- **Fix:** Use one `TryParse` with a fallback in both places.

#### CLI-7 · P3 · Interactive monitor parameters and members exist only for tests
`src/WinMon.Cli/InteractiveMonitor.cs:15`, `:247`, `src/WinMon.Cli/InteractiveState.cs:367` · Effort S–M · Risk Low
- **Fix:** Make `initialState` required and drop the eight initialization parameters. Delete the five-argument `BuildView` overload and `ClampOffset`.

#### CLI-8 · P3 · An unreachable catch, ignored parameters and pass-through helpers
`src/WinMon.Cli/InteractiveMonitor.cs:127`, `TerminalCharts.cs:25`, `TerminalCharts.cs:34`, `CrashCommand.cs:93`, `CliCommand.cs:76`, `ActivityCommands.cs:70` · Effort S · Risk Low
- **Fix:** Delete the catch, the unused parameters and the forwards. Keep the `--no-color` options so existing scripts still parse.

#### CLI-9 · P3 · The fit-and-pad helper is written twice
`src/WinMon.Cli/InteractiveMonitor.cs:524`, `TerminalCharts.cs:213` · Effort S · Risk Low
- **Fix:** Add `TerminalText.Pad` to MonCore.Terminal.

#### CLI-10 · P3 · Package references duplicate those of MonCore.Terminal
`src/WinMon.Cli/WinMon.Cli.csproj:28` · Effort S · Risk Low
- **Fix:** Remove the direct Spectre.Console and System.CommandLine references. Both arrive through MonCore.Terminal.

### WinMon.Mcp

The stdio MCP server, with about 40 read-only diagnostic tools. **Target** `net10.0-windows`. **Dependencies** ModelContextProtocol 2.4.0, Microsoft.Extensions.Hosting 10.0.15, the MonCore projects.

#### MCP-1 · P2 · `get_rolling_usage` throws on a corrupt archive instead of reporting "unavailable"
`src/WinMon.Mcp/RollingUsageTools.cs:41` · Effort S · Risk Low
- **Now:** The catch handles `IOException`, `JsonException` and three other types, but not `InvalidDataException`.
- **Why:** `RollingUsageArchive.LoadAsync` throws `InvalidDataException` for a bad size, a gzip error or the decoded-size limit (`RollingUsageArchive.cs:139`). Every other archive tool catches it.
- **Fix:** Add `InvalidDataException` to the catch. MC-2 removes the root cause.

#### MCP-2 · P3 · The busy-slot block is repeated in 14 tools
`src/WinMon.Mcp/CaptureRuleTools.cs:18` and 13 more sites · Effort S · Risk Low
- **Fix:** Add one `Exclusive(slot, token, body)` helper beside `Historical`.
- **Benefit:** About 70 fewer lines, with the slot release in one place.

#### MCP-3 · P3 · The frame-wait loop is copied four times
`src/MonCore.Headless/HeadlessPerformanceObserver.cs:40`, `src/WinMon.Mcp/IncidentCaptureTools.cs:108`, `IncidentWatchTools.cs:107`, `SystemDiagnosis.cs:119` · Effort S–M · Risk Low–Medium
- **Fix:** Add one `ReadFramesAsync` async enumerable to `HeadlessRuntime`.

#### MCP-4 · P3 · The usage privacy filter is written three times
`src/MonCore.Headless/HeadlessObservationQueries.cs:124`, `src/WinMon.Mcp/UsageArchiveTools.cs:46`, `RollingUsageTools.cs:30` · Effort S · Risk Low
- **Why:** The rule that only public names may be searched is copied by hand.
- **Fix:** Add one overload of `GetUsage` and call it from both archive tools.

#### MCP-5 · P3 · Incident file reads ignore cancellation and keep the slot busy
`src/WinMon.Mcp/IncidentTools.cs:66`, `RecordedDiagnosis.cs:42`, `:163` · Effort S · Risk Low
- **Fix:** Pass the token to the existing `IncidentRecording.Load` overload (`IncidentRecording.cs:72`).

#### MCP-6 · P3 · A string-based identity check duplicates the typed Headless check
`src/WinMon.Mcp/DiagnosticTools.cs:198` · Effort S · Risk Low
- **Fix:** Use `ExpectedIdentity` with `HeadlessObservationQueries.IdentityStatus` (`HeadlessObservationQueries.cs:156`).

#### MCP-7 · P3 · ModelContextProtocol is referenced twice
`src/WinMon.Mcp/WinMon.Mcp.csproj:22` · Effort S · Risk Low
- **Fix:** Remove the reference. It arrives through MonCore.Mcp.

### WinMon.NetworkService

LocalSystem service that runs a kernel ETW session and serves network traffic over an authenticated pipe. **Target** `net10.0-windows` (Store variant). **Dependencies** TraceEvent 3.2.8, ServiceController 10.0.15, MonCore.Windows.

#### NS-1 · P2 · `ServicePolicy` is a test-only pass-through facade
`src/WinMon.NetworkService/ServicePolicy.cs:7` · Effort M · Risk Low
- **Now:** `Load()` checks the install path, then calls `ProtectedServicePolicy.LoadAllowedUsers`, which checks it again. The other members only forward. `CheckProtected` has no caller apart from a reflection test (`tests/WinMon.NetworkService.Tests/ServicePolicyOriginalTests.cs:49`).
- **Why:** SensorService already calls `ProtectedServicePolicy` directly (`src/WinMon.SensorService/Program.cs:48`).
- **Fix:** Call `ProtectedServicePolicy.LoadAllowedUsers(ProtectedServiceEndpoints.Network)`, delete the facade, and move any test case that only exists here into `ProtectedServicePolicyTests`. `ServicePolicyTests.cs` duplicates `ServicePolicyOriginalTests.cs:63` apart from one case.
- **Benefit:** One fewer type, no reflection test, and one place where the policy is tested.

#### NS-2 · P2 · The network and sensor service hosts are copies that have drifted
`src/WinMon.NetworkService/Program.cs:33`, `src/WinMon.SensorService/Program.cs:28` · Effort M · Risk Medium
- **Now:** About 120 of each host's roughly 165 lines are the same code.
- **Why:** The network host chains power transitions and waits for them on stop, while the sensor host fires them and forgets them. Their stop budgets also differ.
- **Fix:** Write one shared host in MonCore.Windows with one power-transition policy and one stop budget.
- **Benefit:** About 110 fewer lines and one lifecycle to review.

#### NS-3 · P2 · The pipe accept loop and rate limits are duplicated, with different overflow behaviour
`src/WinMon.NetworkService/NetworkPipeServer.cs:38`, `src/WinMon.SensorService/SensorPipeServer.cs:25` · Effort M–L · Risk Medium
- **Why:** With 8 clients connected, the network server accepts a ninth client and drops it, while the sensor server stops accepting. `SensorPipeServer.WriteAsync` (`:187`) only forwards.
- **Fix:** Add one `ProtectedPipeListener` beside `ProtectedServicePipe` with a single overflow rule.
- **Benefit:** About 90 fewer lines and one audited accept loop.

#### NS-4 · P3 · Each process probe allocates 64 KB
`src/WinMon.NetworkService/ProcessOwnerProbe.cs:54` · Effort S · Risk Low
- **Now:** Every probe allocates `new char[32768]`, and `Seed()` probes about 300 processes on each collector start. That is about 19 MB against a 6 MiB gen0 budget.
- **Fix:** Reuse one buffer. The probe always runs under the collector lock.

#### NS-5 · P3 · The traffic ledger allocates a `Bytes` object per second per flow
`src/WinMon.NetworkService/NetworkTrafficLedger.cs:369`, `:481` · Effort S · Risk Low
- **Fix:** Make `Bytes` a struct updated through `CollectionsMarshal.GetValueRefOrAddDefault`, and share one add helper.

#### NS-6 · P3 · The return value of `ProcessBatch` is never used
`src/WinMon.NetworkService/EtwNetworkCollector.cs:325` · Effort S · Risk Low
- **Fix:** Make it `void` and correct its doc comment.

### WinMon.NetworkSetup

AOT elevated setup helper for the network service. The same sources build SensorSetup and CollectionSetup. **Target** `net10.0-windows`, win-x64, NativeAOT single file. **Dependencies** linked MonCore.Windows files.

#### NU-1 · P2 · A null token on the setup pipe crashes the elevated helper instead of being rejected
`src/WinMon.NetworkSetup/SetupArguments.cs:34` · Effort S · Risk Low
- **Now:** `MatchesToken` reads `token.Length` without a null check. A request of `{"Token":null}` (`Program.cs:118`) throws `NullReferenceException`, and `tests/WinMon.NetworkSetup.Tests/HandshakeCharacterizationTests.cs:50` pins that crash.
- **Why:** Every other invalid request, including a null operation, is rejected with `UnauthorizedAccessException`. This path fails closed, but with the wrong exception, at a trust boundary.
- **Fix:** Check `token is { Length: 64 }`, and test the null token as another invalid request.

#### NU-2 · P2 · Nine `#if` ladders restate service identity values the helpers already link
`src/WinMon.NetworkSetup/SetupPaths.cs:5`, `SetupArguments.cs:26`, `InstalledFiles.cs:9`, `SetupRegistration.cs:9`, `SetupService.cs:521`, `Program.cs:165` · Effort S–M · Risk Low–Medium
- **Now:** Each ladder hand-codes the service name, executable names, folder, pipe prefix, owner and registry key.
- **Why:** These values are in `ProtectedServiceEndpoints`, which is linked into all three helpers. `ServiceSetupBatchWire.IsPipe` and `IsHex` already implement the argument checks.
- **Fix:** Keep one `#if` that selects the endpoint and package, and derive everything else from it.
- **Benefit:** About 40 fewer lines, and a new variant needs one line instead of nine edits.

#### NU-3 · P3 · `ProtectFile` rebuilds the ACL that `ProtectedInstallation.FileSecurity()` returns
`src/WinMon.NetworkSetup/SetupService.cs:646` · Effort S · Risk Low
- **Why:** Both produce the SDDL `O:BAD:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;0x1200a9;;;BU)`.
- **Fix:** Call `ProtectedInstallation.FileSecurity()`.

#### NU-4 · P3 · `Main` has two identical catch blocks
`src/WinMon.NetworkSetup/Program.cs:20` · Effort S · Risk Low
- **Fix:** Keep only `catch (Exception)`.

### WinMon.SensorService

LocalSystem service that reads sensors through LibreHardwareMonitor and PawnIO. **Target** `net10.0-windows`. **Dependencies** LibreHardwareMonitorLib 0.9.6, ServiceController, MonCore.Windows. The duplicated host and pipe server are reported under NS-2 and NS-3.

#### SS-1 · P3 · Async lambdas inside `Task.Run`, and a third copy of `RunOperationAsync`
`src/WinMon.SensorService/SensorCollectorWorker.cs:235` · Effort S · Risk Low
- **Fix:** Use `Task.Run(() => operation(token))` and delete `RunCloseAsync`.

### WinMon.SensorSetup

The NetworkSetup sources built with `SENSOR_SETUP`, plus the SHA-256-pinned PawnIO installer. **Target** `net10.0-windows`, AOT.

No supported finding of its own. Its identity ladders are NU-2, and its project file is CU-1.

### WinMon.CollectionService

Background service that records trends, recent history and app traffic. **Target** `net10.0-windows`. **Dependencies** ServiceController, MonCore.Windows. Its tests live in MonCore.Windows.Tests.

#### CS-1 · P3 · A lock guards state that only one flow touches, and every poll copies a dictionary
`src/WinMon.CollectionService/CollectionTrafficRecorder.cs:28` · Effort S · Risk Low
- **Why:** `Observe` and `SaveAsync` run one after the other, and the flush only happens after the run has finished (`CollectionArchiveSession.cs:59`).
- **Fix:** Remove the lock, and swap the two dictionaries instead of copying.

### WinMon.CollectionSetup

The NetworkSetup sources built with `COLLECTION_SETUP`. **Target** `net10.0-windows`, AOT. Its compile-time variants are justified: each signed helper contains only its own service.

#### CU-1 · P3 · The three setup project files repeat their AOT, security and link settings
`src/WinMon.CollectionSetup/WinMon.CollectionSetup.csproj:2`, `src/WinMon.SensorSetup/WinMon.SensorSetup.csproj:2`, `src/WinMon.NetworkSetup/WinMon.NetworkSetup.csproj:2` · Effort S · Risk Low–Medium
- **Fix:** Move the shared block into one props file and delete the redundant `AssemblyName` (`WinMon.SensorSetup.csproj:16`).
- **Benefit:** About 40 fewer lines, and one place for the security-relevant build flags.

#### CU-2 · P3 · The shipping elevated helper still recovers a developer-only collector layout
`src/WinMon.NetworkSetup/InstalledFiles.cs:52` · Effort S · Risk Low after migration
- **Now:** `IsLegacyCollection` accepts an install marked by `unsigned-local-test.txt`, which only a git-ignored developer script can create.
- **Fix:** Once developer machines are migrated, delete it, its four call sites, its tests and the paragraph in `docs/DEVELOPMENT.md`.

### CpuTemperatureProbe

Developer probe that runs the sensor service's provider without installing the service. **Target** `net10.0-windows`. **Dependencies** WinMon.SensorService.

No supported finding. It does not overlap TemperatureProbe, which reads only unprivileged counters (`docs/design/TEMPERATURE.md:233`).

### TemperatureProbe (file-based app)

`tools/TemperatureProbe.cs`, a design spike for unprivileged temperature readings. **Target** `net10.0-windows`.

No supported finding.

### WinMon.NetworkProbe

ETW prototype that checks kernel byte accounting against a loopback worker. **Target** `net10.0-windows`. **Dependencies** TraceEvent 3.2.8.

#### NP-1 · P3 · A multi-process lifetime ledger that only ever tracks one process
`tools/WinMon.NetworkProbe/NetworkLedger.cs:4` · Effort S · Risk Low
- **Why:** `NetworkCapture` registers only the worker and drops every other process ID (`NetworkCapture.cs:29`, `:63`). The capacity, eviction, reuse and pruning code never runs in the tool.
- **Fix:** Replace the ledger with a single worker lifetime and trim its tests to match.
- **Benefit:** About 100 fewer tool lines and 80 fewer test lines.

### WinMon.Performance

Deterministic UI benchmark that compiles against WinMon's internals. **Target** `net10.0-windows`. **Dependencies** WinMon.

#### PF-1 · P2 · The measurement loop is pasted six times, and the copies measure differently
`tools/WinMon.Performance/Program.cs:373`, `:411`, `:537`, `:703`, `:869`, `tools/WinMon.Performance/HistoryLayout.cs:27` · Effort M · Risk Low
- **Why:** `HistoryLayout` times with a wall-clock `Stopwatch` and no GC between batches. Every other scenario counts thread cycles after a forced GC, so the numbers are not comparable.
- **Fix:** Add one `MeasureFrames`, one `Timed` and one `PixelHash` helper.
- **Benefit:** About 90 fewer lines.

#### PF-2 · P3 · The benchmark does not treat warnings as errors
`tools/WinMon.Performance/WinMon.Performance.csproj:2` · Effort S · Risk Low
- **Fix:** Add `TreatWarningsAsErrors`, which AGENTS.md requires.

### WinMon.AppExitHost

Test host process that runs only the app's exit path or the diagnostics host. **Target** `net10.0-windows`.

No supported finding.

### Consumer

`packaging/shared-cli-mcp/consumer`, a fixture that restores the shared packages.

#### CN-1 · P3 · The consumer and its checked-in feed are stale, and no script uses them
`packaging/shared-cli-mcp/consumer/Consumer.csproj:9` · Effort S · Risk Low
- **Now:** It pins preview.4. The feed holds four nupkgs (267 KB). The current packages are in `handoff/shared-moncore/6.1.1-shared.2`, and `tools/New-SharedMonCorePackages.ps1` never mentions the consumer.
- **Fix:** Delete `packaging/shared-cli-mcp/` and point `docs/design/SHARED-CLI-MCP.md` at the script and the handoff folder.

### MonCore.Tests

Tests for the portable library. **Target** `net10.0`. **Dependencies** NUnit 4.6.1, NUnit3TestAdapter 5.2.0, Microsoft.NET.Test.Sdk 18.12.0.

#### MCT-1 · P2 · File-persistence tests are not tagged Integration
`tests/MonCore.Tests/PortableArchiveTests.cs:27`, `ResourceTrendArchiveTests.cs:11`, `RollingUsageArchiveTests.cs:10`, `UsageArchiveTests.cs:164`, `IncidentRecordingTests.cs:15` and others · Effort S · Risk Low
- **Why:** `docs/DEVELOPMENT.md:121` places file persistence in Integration. Today the Unit scope writes temp files, and the Integration scope skips these persistence checks.
- **Fix:** Tag the I/O tests. Keep pure validation in Unit by creating directories lazily.

#### MCT-2 · P3 · Older RestartHistory tests duplicate stricter ones
`tests/MonCore.Tests/RestartHistoryTests.cs:246`, `:365`, `:797` · Effort S · Risk Low
- **Why:** `RestartHistoryReadTests.cs:95` and `RestartHistorySaveTests.cs:338` already cover the same cases, and also check the warnings and stream state.
- **Fix:** Delete the four tests and `FailingStream`.

### MonCore.Windows.Tests

Tests for the Windows adapter and for CollectionService. **Target** `net10.0-windows` (Store variant).

#### MWT-1 · P2 · Private members are bound by string reflection despite `InternalsVisibleTo`
`tests/MonCore.Windows.Tests/StressGraphicsBatchPolicyTests.cs:50`, `GpuThermalLifetimeTests.cs:41`, `TemperatureCollectorTests.cs:16`, `ProtectedServiceVerificationTests.cs:23`, `NativeHistoryEnumerationCharacterizationTests.cs:16` · Effort M · Risk Low
- **Why:** A rename compiles and only fails when the tests run, which is what AGENTS.md wants to avoid.
- **Fix:** Make the members `internal` and call them directly.

#### MWT-2 · P2 · Two copies of the same manual clock and timer
`tests/MonCore.Windows.Tests/ServiceControlCharacterizationTests.cs:544`, `ServiceStartupCharacterizationTests.cs:490` · Effort S · Risk Low
- **Fix:** Keep the superset as one `ManualClock` file.
- **Benefit:** About 105 fewer lines.

#### MWT-3 · P2 · Native pipe, process and file tests run in the Unit scope
`tests/MonCore.Windows.Tests/NetworkServiceClientTests.cs:11`, `CollectionRecentRecorderTests.cs:19`, `CollectionTrafficRecorderTests.cs:22`, `BackgroundAppTrafficTests.cs:16` and others · Effort S · Risk Low
- **Fix:** Tag them Integration, as their neighbours already are.

#### MWT-4 · P3 · `ServiceIntegrationTests` repeats existing tests and is misnamed
`tests/MonCore.Windows.Tests/ServiceIntegrationTests.cs:11` · Effort S · Risk Low
- **Fix:** Delete the duplicate guard test, move the CPU parent-PID test into `WindowsCpuSamplerTests`, and delete the file.

### MonCore.Headless.Tests

Tests for the headless runtime and the Terminal and MCP helpers. **Target** `net10.0`.

#### MHT-1 · P3 · Three near-identical frame-source fakes, one with a counter nothing reads
`tests/MonCore.Headless.Tests/HeadlessOwnershipTests.cs:141`, `TransportBoundaryTests.cs:204`, `HeadlessRuntimeTests.cs:206` · Effort S · Risk Low
- **Fix:** Replace them with one `FakeFrameSource`.

#### MHT-2 · P3 · Two `TerminalText` tests duplicate a stronger one
`tests/MonCore.Headless.Tests/HeadlessRuntimeTests.cs:59`, `TransportBoundaryTests.cs:112` · Effort S · Risk Low
- **Fix:** Delete both. `TransportBoundaryTests.cs:118` covers them.

#### MHT-3 · P3 · The idle-restart test waits a fixed 100 ms on a timer
`tests/MonCore.Headless.Tests/HeadlessRuntimeTests.cs:133` · Effort S · Risk Low
- **Fix:** Wait for the first source's disposal signal instead.

#### MHT-4 · P3 · Redundant ModelContextProtocol reference
`tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj:13` · Effort S · Risk Low
- **Fix:** Delete it. It arrives through MonCore.Mcp.

### WinMon.Tests

NUnit tests for the WPF app: 7,037 tests taking 580.7 s in the last full run. **Target** `net10.0-windows` (Store variant).

#### WT-1 · P1 · More than half of the runtime tests the smoke harness itself
`tests/WinMon.Tests/Diagnostic*CharacterizationTests.cs` (38 files, 692 cases), for example `DiagnosticFeatureWorkflowCharacterizationTests.cs:250` (39.5 s for one test) · Effort L · Risk Medium
- **Why:** These files take 326.7 s of 580.7 s. Many cases pin the harness's own rules: its layout rejection, PNG write failures, cancellation and invalid output folders. `Verify.ps1 -Smoke` already exercises the harness for real.
- **Fix:** Delete the cases that only test the harness. Keep the ones that assert app behaviour through it.

#### WT-2 · P2 · Tests bind to compiler-generated closure and lambda names
`tests/WinMon.Tests/DiagnosticConnectionEndpointCharacterizationTests.cs:45`, `DiagnosticMetricCaptureCharacterizationTests.cs:262`, `DiagnosticGaugeRecorderCharacterizationTests.cs:136`, `DiagnosticCapturedHelpersCharacterizationTests.cs:129` · Effort S–M · Risk Low
- **Why:** Reordering one lambda breaks these tests at run time. This has happened before (`docs/design/CRASH-SUMMARIES.md:134`). `CapturedDiagnostic` has no callers.
- **Fix:** Promote the members to named internal ones, or delete the tests as part of WT-1.

#### WT-3 · P2 · Private reflection where AGENTS.md asks for internal members
`tests/WinMon.Tests/GuidedTourExitCharacterizationTests.cs:20`, `AiPortLookupTests.cs:121`, `NormalShutdownCharacterizationTests.cs:541`, `UpdateLocalStateTests.cs:58` and others · Effort M · Risk Low
- **Why:** About 40 sites set private fields by name. Three of them bypass members that `MainWindow.Internal.cs` already provides (`:48`, `:70`, `:220`).
- **Fix:** Add about five named members to `MainWindow.Internal.cs` and `UpdateRuntime`, and use them.

#### WT-4 · P2 · 27 fixtures copy the MainWindow setup that `UpdateUi` provides
`tests/WinMon.Tests/WindowUpdateCheckCharacterizationTests.cs:20` (the original); copies such as `CaptureMenuCharacterizationTests.cs:30`, `ThemeApplicationCharacterizationTests.cs:24`, `TrayStatusCharacterizationTests.cs:24` · Effort M · Risk Low–Medium
- **Fix:** Move `UpdateUi` into a shared `TestMainWindow : IDisposable` and use it everywhere.
- **Benefit:** About 800 to 1,000 fewer lines and one cleanup policy.

#### WT-5 · P2 · Dispatcher-pump helpers are copied about 20 times, four without a timeout
`tests/WinMon.Tests/FlightRecorderEntryCharacterizationTests.cs:486`, `PreferencesApplyCharacterizationTests.cs:362`, `ResourceTrendLifecycleTests.cs:282`, `UsageFrameCharacterizationTests.cs:403` · Effort M · Risk Low
- **Why:** The four copies without a timeout hang the whole run, with no message, if a task never completes.
- **Fix:** Add one `Run(Func<Task>, timeout)` helper and one `PumpUntil` helper.
- **Benefit:** About 300 fewer lines, and a hang becomes a failure.

#### WT-6 · P3 · Tree walkers are copied 28 times
`tests/WinMon.Tests/SettingsLayoutTests.cs:1510`, `InfoWindowTests.cs:332` and others · Effort S · Risk Low
- **Fix:** Add one `TestTree.Logical<T>` and one `TestTree.Visual<T>`.

#### WT-7 · P3 · Manifest verification tests repeat the shared characterization
`tests/WinMon.Tests/UpdateTests.cs:49` · Effort S · Risk Low
- **Fix:** Delete them, or compile `tests/Shared/UpdateManifestCharacterizationTests.cs` in their place.

#### WT-8 · P3 · An unused binary fixture
`tests/WinMon.Tests/Fixtures/restart-history-v1.bin`, `tests/WinMon.Tests/WinMon.Tests.csproj:33` · Effort S · Risk Low
- **Why:** No WinMon.Tests code reads it, and it is byte-identical to the MonCore.Tests fixture.
- **Fix:** Delete it and point `docs/design/UPDATE-RESTART-HISTORY.md:178` at the MonCore.Tests copy.

#### WT-9 · P3 · The largest test project does not treat warnings as errors
`tests/WinMon.Tests/WinMon.Tests.csproj:2` · Effort S · Risk Low
- **Fix:** Add `TreatWarningsAsErrors`. A focused build shows 0 warnings today.

#### WT-10 · P3 · A one-second sleep for an assertion that accepts null
`tests/WinMon.Tests/ResourceSamplingTests.cs:136` · Effort S · Risk Low
- **Fix:** Drop the sleep and the second read.

### tests/Shared (linked sources)

Test sources compiled into WinMon.Tests, WinMon.Cli.Tests and WinMon.Mcp.Tests.

#### SH-1 · P2 · Two fake GitHub-release harnesses with overlapping cases
`tests/Shared/ToolUpdateTests.cs:331`, `tests/Shared/ToolInstallationDetectionTestsBase.cs:258` · Effort M · Risk Low
- **Why:** Five cases repeat each other: the corrupt payload, the oversized chunk, the foreign redirect, the stale release and the Store build. WinMon.Tests adds another two stream doubles and two handlers.
- **Fix:** Add one `FakeGitHubRelease.cs` and delete the duplicate cases.
- **Benefit:** About 200 fewer lines.

#### SH-2 · P3 · Store builds run the same assertion 43 times
`tests/Shared/ToolInstallationDetectionTestsBase.cs:190` · Effort S · Risk Low
- **Fix:** Use one dedicated Store test and `Assert.Ignore` elsewhere, as `ToolUpdateTests.cs:292` does.

#### SH-3 · P3 · Private reflection into the setup brokers
`tests/Shared/NetworkSetupExtractionCharacterizationTests.cs:15`, `tests/WinMon.Tests/SensorSetupBrokerTests.cs:113` · Effort S · Risk Low
- **Fix:** Make the methods `internal` and call them directly.

### WinMon.Cli.Tests

Tests for the CLI. **Target** `net10.0-windows`.

#### CT-1 · P2 · Opaque SHA-256 fingerprints for 98 views and 200 key groups
`tests/WinMon.Cli.Tests/InteractiveViewCharacterizationTests.cs:26`, `InteractiveInputCharacterizationTests.cs:20`, `PreparedInteractiveInput.cs:127` · Effort M · Risk Low–Medium
- **Why:** A hash change cannot be reviewed. Commit `05ee203b` rewrote 48 hashes for a 5-line copy change. The input matrix runs 10,000 transitions per test run.
- **Fix:** Keep the readable representative snapshots and replace the hash layer with readable expectations.

### WinMon.Mcp.Tests

Tests for the MCP server. **Target** `net10.0-windows`.

#### MT-1 · P2 · The query test harness is copied into four files
`tests/WinMon.Mcp.Tests/ConnectionQueryCharacterizationTests.cs:357`, `ProcessQueryCharacterizationTests.cs:388`, `ServiceQueryCharacterizationTests.cs:333`, `TrafficQueryCharacterizationTests.cs:316` · Effort M · Risk Low
- **Fix:** Add one `QueryHarness.cs` with the clock, source, guarded owner and harness.
- **Benefit:** About 300 fewer lines.

#### MT-2 · P3 · Tests pin `NullReferenceException` for `null!` inputs
`tests/WinMon.Mcp.Tests/HardwareProjectionCharacterizationTests.cs:312`, `ResponseBudgetCharacterizationTests.cs:165`, `PerformanceAggregationCharacterizationTests.cs:209` · Effort S · Risk Low
- **Fix:** Delete the NRE-only assertions.

### WinMon.NetworkService.Tests

Tests for the network service. **Target** `net10.0-windows`.

#### NST-1 · P2 · About 15 private collector members are reached by reflection
`tests/WinMon.NetworkService.Tests/EtwCallbackFixture.cs:67`, `CollectorOwnershipState.cs:9`, `CollectorRuntimeFixture.cs:185` · Effort M · Risk Low
- **Fix:** Make the members and the two nested types `internal`.
- **Benefit:** About 120 fewer lines of reflection.

#### NST-2 · P3 · A second ownership fixture and probe fake
`tests/WinMon.NetworkService.Tests/CollectorOwnershipCharacterizationTests.cs:18` · Effort S · Risk Low
- **Fix:** Add the error hooks to `CollectorRuntimeFixture.Probe` and use it.

#### NST-3 · P3 · Tests pin `NullReferenceException` for a null event or address
`tests/WinMon.NetworkService.Tests/EtwCallbackCharacterizationTests.cs:145`, `:166` · Effort S · Risk Low
- **Fix:** Delete both.

### WinMon.NetworkSetup.Tests

Tests for the elevated setup helper. **Target** `net10.0-windows`, x64.

#### NUT-1 · P2 · Package reflection and the all-throwing host are copied
`tests/WinMon.NetworkSetup.Tests/HandshakeCharacterizationTests.cs:197`, `InstallPreparationCharacterizationTests.cs:144`, `SetupHostTests.cs:380` · Effort M · Risk Low
- **Fix:** Add one linked test file with `OwnedPackage` and a fail-closed `Guarded` host, and make `SetupHost` a record.

#### NUT-2 · P2 · Pipe handshake tests duplicate in-memory tests of the same method
`tests/WinMon.NetworkSetup.Tests/HandshakeCharacterizationTests.cs:23`, `tests/WinMon.CollectionSetup.Tests/CollectionSetupExchangeTests.cs:22` · Effort M · Risk Low
- **Why:** `Program.ExchangeSetupRequestAsync` contains no `#if`, yet it is tested twice, once over a real pipe.
- **Fix:** Move the in-memory tests to NetworkSetup.Tests and keep one pipe round trip.
- **Benefit:** About 150 fewer lines.

#### NUT-3 · P3 · Seventeen private members are bound by string reflection
`tests/WinMon.NetworkSetup.Tests/NativeQueryCharacterizationTests.cs:16` and eight more files · Effort S · Risk Low
- **Fix:** Make the members `internal` and delete the six `Bind` helpers.

#### NUT-4 · P3 · Tests pin runtime-generated exception details
`tests/WinMon.NetworkSetup.Tests/ProtectedInstallationCharacterizationTests.cs:128`, `NativeQueryCharacterizationTests.cs:89`, `:102` · Effort S · Risk Low
- **Fix:** Assert only that an exception is thrown.

### WinMon.NetworkProbe.Tests

Tests for the network probe tool. **Target** `net10.0-windows`.

#### NPT-1 · P3 · The synthetic TraceEvent fixture duplicates NetworkService.Tests
`tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs:221`, `tests/WinMon.NetworkService.Tests/EtwCallbackFixture.cs:13` · Effort S · Risk Low
- **Fix:** Keep one `SyntheticTraceEvent` in tests/Shared.

#### NPT-2 · P3 · A test pins an NRE for a null event
`tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs:128` · Effort S · Risk Low
- **Fix:** Delete it.

### WinMon.SensorService.Tests

Tests for the sensor service. **Target** `net10.0-windows`.

#### SST-1 · P3 · Fixed sleeps stand in for watchdog conditions
`tests/WinMon.SensorService.Tests/SensorCollectorManagerTests.cs:212`, `:271`, `:289`, `:309` · Effort S · Risk Low
- **Fix:** Wait for each condition with a deadline, as the same file already does at `:22`.

### WinMon.SensorSetup.Tests

Tests for the `SENSOR_SETUP` build. **Target** `net10.0-windows`.

#### SUT-1 · P3 · Seven linked test files exercise no sensor-specific code
`tests/WinMon.SensorSetup.Tests/WinMon.SensorSetup.Tests.csproj:16` · Effort S · Risk Low
- **Fix:** Remove the seven links. The same tests still run in NetworkSetup.Tests.

### WinMon.CollectionSetup.Tests

Tests for the `COLLECTION_SETUP` build. **Target** `net10.0-windows`.

#### CUT-1 · P2 · Partial setup hosts fall back to real SCM, registry and ACL operations
`tests/WinMon.CollectionSetup.Tests/SetupBeginTests.cs:250`, `CollectionInstallTransactionTests.cs:17`, `tests/WinMon.SensorSetup.Tests/SensorSetupPathsTests.cs:76`, `tests/WinMon.NetworkSetup.Tests/SetupLeaseTests.cs:57` · Effort S after NUT-1 · Risk Low
- **Why:** Any member a fixture does not override runs the real operation. If a regression went past the expected stop, a test run on an elevated machine would register a service or write HKLM keys.
- **Fix:** Build these fixtures from the fail-closed `Guarded` host.

### Installers (packaging)

`packaging/WinMon.iss`, `WinMon.Cli.iss`, `WinMon.Mcp.iss`, the shared includes, and the MSIX manifest. The MSIX resource languages match the ten string tables.

#### IN-1 · P3 · Three Inno scripts repeat the downgrade, conflict and PATH-removal code
`packaging/WinMon.Cli.iss:62`, `packaging/WinMon.Mcp.iss:70`, `packaging/WinMon.iss:225` · Effort S–M · Risk Medium (no automated test)
- **Fix:** Add one include parameterised by the app ID and conflict message, and one `RemovePathEntry` helper. This follows the existing `InstallDirectoryChecks.iss` pattern.

## Cross-project findings

- **Small domain rules copied across the desktop app, the CLI and MCP.** Service matching (CLI-1), incident windows (CLI-2), crash names and hex (CLI-3), TCP state text (CLI-4), connection ranking (WA-1) and the usage privacy filter (MCP-4) each exist two or three times. MonCore already has the right homes for them: `UsageQuery`, `ProcessSearch`, `ConnectionQuery` and `CrashGroups`.
- **Duplicated pairs in the elevated services that have already drifted.** Several pairs of security-relevant code differ in behaviour:
  - the service identity checks (MW-1)
  - the setup brokers (WA-2)
  - the update allow-lists (WA-3)
  - the service hosts (NS-2)
  - the pipe accept loops (NS-3)
  - the setup identity values (NU-2)

  Consolidating each pair gives one place to review.
- **Native interop declared per file** (MW-2, MW-3). SCM, PDH, OpenProcess and SDDL imports are repeated. `QueryFullProcessImageName` alone has four implementations (`ProcessImagePathProvider.cs:86`, `WindowsProcessDetailsReader.cs:78`, `ProcessIconProvider.cs:56`, `ProcessOwnerProbe.cs:58`).
- **String reflection despite `InternalsVisibleTo`.** The pattern appears in MWT-1, NST-1, NUT-3, WT-2, WT-3 and SH-3. AGENTS.md asks for named internal members, so that a rename fails the build rather than the test run.
- **Tests that pin accidental `NullReferenceException`s** left over from the CRAP remediation pass: MT-2, NST-3, NPT-2, NUT-4, and the null-token test behind NU-1. Deleting them as one policy frees production code to validate its inputs.
- **Category drift.** Persistence and native tests are missing the `Integration` tag (MCT-1, MWT-3), so `-TestScope Unit` touches the disk and `-TestScope Integration` skips checks.
- **Warnings-as-errors is set per project** and is missing from WinMon.Tests and WinMon.Performance (WT-9, PF-2).
- **Package pins repeated across projects.** ModelContextProtocol (MCP-7, MHT-4), Spectre.Console and System.CommandLine (CLI-10), and ServiceController in the three service projects.

## Recommended remediation roadmap

### 1. Quick wins (S effort, low risk)

- **Bugs:** MCP-1, NU-1, MC-1.
- **Dead code:** WA-4, WA-10, WA-11, WA-14, MW-6, MW-7, NS-6, NU-3, NU-4, CLI-8, CLI-10, MCP-7, MHT-4, WT-8, CN-1.
- **Performance:** WA-8, WA-9, MC-5, NS-4, NS-5.
- **Tests:** MCT-1, MWT-3, MWT-4, MHT-2, MHT-3, MT-2, NST-3, NPT-2, NUT-4, SST-1, SUT-1, WT-9, WT-10, PF-2.

### 2. High-value simplifications (S–M effort)

- **Shared code:** MW-1, MW-2, MW-4, MW-5, MC-2, MC-4, WA-2, WA-3, WA-5, WA-12, WA-13, WA-15 to WA-18, CLI-1, CLI-3 to CLI-7, CLI-9, MCP-2 to MCP-6, MH-1, MH-2, NS-1, NU-2, CU-1, SS-1, CS-1.
- **Test infrastructure:** MWT-1, MWT-2, NST-1, NST-2, NUT-1 to NUT-3, CUT-1, MT-1, MHT-1, SH-1 to SH-3, WT-2 to WT-7, NPT-1.
- **Tools:** PF-1, NP-1, MC-3, MC-6, WA-7, IN-1.

### 3. Larger architectural improvements (M–L effort)

- **WA-1:** the Connections tab on `ConnectionQuery`.
- **WA-6:** extract Ask AI from MainWindow.
- **NS-2 and NS-3:** a shared service host and pipe listener.
- **CLI-2:** a portable incident collector.
- **WT-1:** trim the harness-only diagnostic tests.
- **CT-1:** readable CLI snapshots.
- **CU-2:** remove the developer-only recovery once developer machines are migrated.

## Audit coverage

| Target | Kind | In solution | Status |
|---|---|---|---|
| MonCore | Library | Yes | Audited |
| MonCore.Windows | Library | Yes | Audited |
| MonCore.Headless | Library | Yes | Audited |
| MonCore.Terminal | Library | Yes | Audited |
| MonCore.Mcp | Library | Yes | Audited |
| WinMon | WPF app | Yes | Audited |
| WinMon.Cli | Executable | Yes | Audited |
| WinMon.Mcp | Executable | Yes | Audited |
| WinMon.NetworkService | Service | Yes | Audited |
| WinMon.NetworkSetup | AOT helper | Yes | Audited |
| WinMon.SensorService | Service | Yes | Audited |
| WinMon.SensorSetup | AOT helper | Yes | Audited |
| WinMon.CollectionService | Service | Yes | Audited |
| WinMon.CollectionSetup | AOT helper | Yes | Audited |
| CpuTemperatureProbe | Tool | No | Audited |
| TemperatureProbe | File-based app | No | Audited |
| WinMon.NetworkProbe | Tool | Yes | Audited |
| WinMon.Performance | Benchmark | No (built by Verify.ps1) | Audited |
| WinMon.AppExitHost | Test host | Yes | Audited |
| Consumer | Package fixture | No | Audited |
| MonCore.Tests | Tests | Yes | Audited |
| MonCore.Windows.Tests | Tests | Yes | Audited |
| MonCore.Headless.Tests | Tests | Yes | Audited |
| WinMon.Tests | Tests | Yes | Audited |
| WinMon.Cli.Tests | Tests | Yes | Audited |
| WinMon.Mcp.Tests | Tests | Yes | Audited |
| WinMon.NetworkService.Tests | Tests | Yes | Audited |
| WinMon.NetworkSetup.Tests | Tests | Yes | Audited |
| WinMon.NetworkProbe.Tests | Tests | Yes | Audited |
| WinMon.SensorService.Tests | Tests | Yes | Audited |
| WinMon.SensorSetup.Tests | Tests | Yes | Audited |
| WinMon.CollectionSetup.Tests | Tests | Yes | Audited |
| WinMon desktop installer | Inno Setup | n/a | Audited |
| WinMon CLI installer | Inno Setup | n/a | Audited |
| WinMon MCP installer | Inno Setup | n/a | Audited |
| WinMon MSIX | MSIX | n/a | Audited |

**Exclusions.**
- `artifacts/` and `.artifacts/` are git-ignored. They hold three full copies of an older tree, one worktree and five probe projects.
- `artifacts/toolchain/innosetup-6.7.3/Examples` is third-party sample code.
- `handoff/` contains built packages only.
- Generated `Strings.Designer.cs` and the translated `.resx` content were checked for key usage only.

**Method.** Nine read-only auditors each reviewed one part of the repository. The lead checked each auditor's key claims against the code and validated every reference in this report: each cited file exists, and each cited line is within that file. No build or test run was needed to support a finding. One scratch program confirmed the SDDL equality behind NU-3.

**Limitations.** The largest projects were read deeply on their hot paths, trust boundaries and test infrastructure, and only sampled elsewhere:
- **WinMon:** the Ask AI skill readers, Settings page builders, most `WindowDiagnostics` scenario files, the FlightRecorder event code and XAML markup were not read deeply.
- **MonCore.Windows:** about 3,000 lines of hardware inventory, stress, history-event and dump code were only skimmed.
- **MonCore:** the ServiceTree grouping and archive aggregation bodies were not read deeply.
- **WinMon.Tests:** most test bodies outside the infrastructure were grepped only.

WT-1's runtime figures come from the last full Verify run (`artifacts/verify/20261221-122944-982-desktop`), not a fresh run.
