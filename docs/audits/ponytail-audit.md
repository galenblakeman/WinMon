# WinMon Ponytail Audit

## Executive summary

WinMon samples Windows resource and process activity and presents it through a WPF desktop app, CLI, and MCP server. Optional Windows services collect network traffic, hardware readings, and longer-running history. The audit assumed one Windows workstation, roughly one desktop publication per second, two-second background and sensor sampling, multiple bounded diagnostic requests, and up to a full day of minute rollups or a month of daily reports.

**31 of 31 .NET projects audited.** One solution contains 28 projects. The package consumer, CPU temperature probe, and WPF performance harness are standalone projects. The review also covered three Inno Setup build targets and the script-driven MSIX package.

| Scope | Discovered | Audited | P1 | P2 | P3 | Total findings |
|---|---:|---:|---:|---:|---:|---:|
| .NET projects | 31 | 31 | 0 | 5 | 3 | 8 |
| Additional packaging targets | 4 | 4 | 0 | 0 | 1 | 1 |
| Combined | 35 | 35 | 0 | 5 | 4 | 9 |

The highest-value changes are to stream large compressed archives directly into the parser, aggregate rolling usage once per app, remove the MCP runtime forwarding layer, and give the WPF fixtures typed access to the behavior they exercise. Installer and setup consolidation can reduce duplicate code while preserving authorization, deployment checks, and product-specific lifecycle behavior.

**Snapshot.** WinMon 6.4.5, installed and pinned SDK 10.0.405. The review began at `8cc539b9`. It also covered the disk-history change in `396d880e`, which landed during the audit. The working tree contained concurrent diagnostic edits. Findings are anchored to the working-tree source read during the review. Priorities reflect demonstrated impact and the scope of the simplification. Performance benefits are estimates from the code and collection limits.

## Project summary

| Project | P1 | P2 | P3 | Total | Status |
|---|---:|---:|---:|---:|---|
| Consumer | 0 | 0 | 0 | 0 | Audited |
| MonCore.Headless | 0 | 0 | 0 | 0 | Audited |
| MonCore.Mcp | 0 | 0 | 0 | 0 | Audited |
| MonCore.Terminal | 0 | 0 | 0 | 0 | Audited |
| MonCore.Windows | 0 | 0 | 0 | 0 | Audited |
| MonCore | 0 | 2 | 0 | 2 | Audited |
| WinMon.Cli | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionService | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.Mcp | 0 | 1 | 0 | 1 | Audited |
| WinMon.NetworkService | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorService | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon | 0 | 0 | 1 | 1 | Audited |
| MonCore.Headless.Tests | 0 | 0 | 0 | 0 | Audited |
| MonCore.Tests | 0 | 0 | 0 | 0 | Audited |
| MonCore.Windows.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.AppExitHost | 0 | 1 | 0 | 1 | Audited |
| WinMon.Cli.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Mcp.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkProbe.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkService.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorService.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Tests | 0 | 1 | 0 | 1 | Audited |
| CpuTemperatureProbe | 0 | 0 | 1 | 1 | Audited |
| WinMon.NetworkProbe | 0 | 0 | 1 | 1 | Audited |
| WinMon.Performance | 0 | 0 | 0 | 0 | Audited |

| Additional packaging target | P1 | P2 | P3 | Total | Status |
|---|---:|---:|---:|---:|---|
| WinMon desktop installer | 0 | 0 | 1 | 1 | Audited |
| WinMon CLI installer | 0 | 0 | 0 | 0 | Audited |
| WinMon MCP installer | 0 | 0 | 0 | 0 | Audited |
| WinMon MSIX | 0 | 0 | 0 | 0 | Audited |

## Detailed findings by project

### Consumer

Audited. Reviewed the small entry point, four direct package references, lockfile, local feed, and handoff instructions. The entry point touches a type from each package. The explicit package references and locked dependency graph are part of the package compatibility check. No supported finding. [Program.cs](../../packaging/shared-cli-mcp/consumer/Program.cs#L7), [handoff procedure](../design/SHARED-CLI-MCP.md#L70)

### MonCore.Headless

Audited. Reviewed the portable sampling runtime, leases, idle shutdown, ordered reporting, query contracts, capture, and performance observers. Fake sources and Windows implementations provide concrete uses for the provider seams. Collector serialization and waiter cancellation have separate lifecycle requirements. No supported finding.

### MonCore.Mcp

Audited. Reviewed response records, disclosure and freshness gates, and response sizing. Structured and text payload representations serve separate protocol consumers and both contribute to the tested response budget. No supported finding.

### MonCore.Terminal

Audited. Reviewed command actions, navigation, table and chart rendering, terminal text handling, and the live input/render loop against WinMon.Cli call sites. The host callbacks serve the reusable terminal loop and its restoration behavior. No supported finding.

### MonCore.Windows

Audited. Traced Windows frame collection and representative native sampling, protected service communication, and archive paths. Network and sensor protocol surfaces have distinct contracts, endpoints, and bounds. Hardware and sampling interfaces are exercised through fake readers. No supported finding.

### MonCore

Audited. Reviewed sampling, usage and resource history, portable reports, archive bounds, and native-free dependency boundaries.

#### PTA-001 · P2 · Stream compressed archive reads

**Evidence.** The trend and rolling-usage readers decompress into a growing `MemoryStream`, rewind it, and then deserialize. A large valid checkpoint therefore has a full decoded byte buffer in memory while the object model is being allocated. The decoded limits are 64 MiB and 128 MiB respectively. Trend reads reach the desktop, CLI, MCP, and background service. The incident archive already uses a bounded read stream directly over its decompressor. [ResourceTrendArchive.cs:350](../../src/MonCore/Monitoring/ResourceTrendArchive.cs#L350), [RollingUsageArchive.cs:116](../../src/MonCore/Monitoring/RollingUsageArchive.cs#L116), [IncidentRecording.cs:72](../../src/MonCore/Monitoring/IncidentRecording.cs#L72), [BoundedStream.cs:19](../../src/MonCore/Monitoring/BoundedStream.cs#L19)

**Simplification and benefit.** Feed decompressed bytes to the JSON reader through the existing bounded-stream pattern. Add the asynchronous read path to that stream so cancellation remains effective. Preserve compressed and decoded limits, validation, and error handling. Both loaders can delete their full-payload buffer and copy step, reducing temporary allocations on large loads.

**Effort.** About 1 day. **Regression risk.** Medium. Verify legacy and current archives, trailing data, decoded limits, cancellation, and malformed input with the focused archive tests.

#### PTA-002 · P2 · Fold rolling usage into per-app totals in one pass

**Evidence.** A 24-hour query can encounter up to 1,440 minute records with 512 app totals each. `Query` groups all selected totals into per-app buffers, then re-enumerates those groups for CPU, I/O, GPU, and GPU presence. A common case with the same apps active across many minutes retains many references to produce a comparatively small result. The desktop Ask AI path and the MCP rolling-usage tool both use the query. The upper bound is a source-derived limit. [RollingUsageArchive.cs:9](../../src/MonCore/Monitoring/RollingUsageArchive.cs#L9), [RollingUsageArchive.cs:89](../../src/MonCore/Monitoring/RollingUsageArchive.cs#L89), [AiSkillData.cs:98](../../src/WinMon/AI/AiSkillData.cs#L98), [RollingUsageTools.cs:25](../../src/WinMon.Mcp/RollingUsageTools.cs#L25)

**Simplification and benefit.** Accumulate each app's totals, latest display metadata, and GPU presence as its minute is visited. Keep the current case-insensitive identity rule, result order, CPU saturation, and minute coverage. Temporary state then scales primarily with distinct apps, and each app-minute row is processed once.

**Effort.** About 1 day. **Regression risk.** Medium. Compare old and new results across missing GPU readings, repeated app keys, incomplete windows, and the archive's largest supported workload.

### WinMon.Cli

Audited. Reviewed command registration, reports and watch, capture, history, traffic, setup entry points, and shared terminal dependencies. The background coordination separates live terminal input, sampling, and file writes. No supported finding.

### WinMon.CollectionService

Audited. Reviewed SCM startup and shutdown, sample collection, archive sessions, health records, and recent-history checkpoints. The fake sample source exercises timing and failure paths. Background writes preserve sample cadence and bounded shutdown. No supported finding.

### WinMon.CollectionSetup

Audited. Reviewed the NativeAOT helper, linked setup implementation, authorization, deployment and removal behavior, and collection-specific tests. Compile-time settings specialize the helper and preserve standalone deployment. No supported finding.

### WinMon.Mcp

Audited. Reviewed stdio startup, sampling composition, diagnostics and response paths, and representative history, capture, and parity tests.

#### PTA-003 · P2 · Remove the sampling API mirror

**Evidence.** `SamplingOwner` exposes its `HeadlessRuntime` and mirrors 12 of its members without translating inputs, changing results, or enforcing policy. The diagnostic tools and response envelope consume the mirrors. A runtime signature change in a forwarded operation consequently needs a matching edit in this Windows adapter. The host separately needs the owner for service startup and disposal. [SamplingOwner.cs:23](../../src/WinMon.Mcp/SamplingOwner.cs#L23), [DiagnosticTools.cs:13](../../src/WinMon.Mcp/DiagnosticTools.cs#L13), [Responses.cs:33](../../src/WinMon.Mcp/Responses.cs#L33), [Program.cs:68](../../src/WinMon.Mcp/Program.cs#L68)

**Simplification and benefit.** Supply the existing runtime directly to the tools and response builder. Keep the Windows factory and hosted lifecycle in `SamplingOwner`. Delete the forwarding surface and use the portable test runtime for fixtures that only need sampling.

**Effort.** About 1–2 days including fixture migration. **Regression risk.** Medium. Exercise startup, stdio diagnostics, idle restart, cancellation, and single ownership at shutdown.

### WinMon.NetworkService

Audited. Reviewed LocalSystem entry, named-pipe subscriptions, ETW collection and process attribution, and the service tests. The authorization, ETW loss handling, and bounded client lifecycle have concrete roles. No supported finding.

### WinMon.NetworkSetup

Audited. Reviewed the NativeAOT entry, linked source, setup package transaction, handshake, authorization, and rollback. Narrow shared source links keep packaging independent and allow product-specific compilation. No supported finding.

### WinMon.SensorService

Audited. Reviewed the hardware provider, collector/watchdog, pipe protocol, request bounds, and service tests. The provider seam supports deterministic collector tests and isolates native acquisition. The async operations have hardware and shutdown constraints. No supported finding.

### WinMon.SensorSetup

Audited. Reviewed the NativeAOT setup executable, source-linked setup lifecycle, hardware prerequisite, and service policy. The signed setup lifecycle and product-specific input checks justify the separate helper. No supported finding.

### WinMon

Audited. Reviewed WPF startup, sampling and diagnostic wiring, representative controls, Ask AI and archive flows, and the optional setup brokers.

#### PTA-004 · P3 · Use one implementation for staging signed setup assets

**Evidence.** Network and background collection use one extraction method with a selectable asset list. The sensor broker repeats its account access rules, private directory creation, cancellation check per file, and exclusive file creation. A change to the common staging sequence currently needs to reach both implementations. The sensor cancellation fixture exercises extraction on an owned directory. [NetworkSetupBroker.cs:285](../../src/WinMon/Monitoring/NetworkSetupBroker.cs#L285), [SensorSetupBroker.cs:248](../../src/WinMon/Monitoring/SensorSetupBroker.cs#L248), [SensorSetupBrokerTests.cs:163](../../tests/WinMon.Tests/SensorSetupBrokerTests.cs#L163)

**Simplification and benefit.** Share directory creation and resource extraction in one internal helper parameterized by the assets and missing-resource message. Preserve per-product package metadata, timeouts, handshake and cleanup. One implementation owns access rules and exclusive output creation for all three setup paths.

**Effort.** Half a day to 1 day. **Regression risk.** Medium because the files are staged for elevated helpers. Verify cancellation, directory permissions, exclusive creation, and the expected assets in each setup bundle.

### MonCore.Headless.Tests

Audited. Reviewed runtime, observer and query fixtures, shared terminal/MCP contract tests, package references, and fakes. The separate fixtures cover cancellation, temporal ordering, and transport contracts. No supported finding.

### MonCore.Tests

Audited. Reviewed representative sample session, usage and resource archive, persistence, ranking, and boundary tests. Archive fixtures separately cover format compatibility, coverage, and validation. No supported finding in the test project. The focused archive run passed 71 tests.

### MonCore.Windows.Tests

Audited. Reviewed native sampler and hardware fakes, representative archive, protocol and service coverage, and shared test references. The cases with native prerequisites serve separate paths from deterministic tests. No supported finding.

### WinMon.AppExitHost

Audited. Reviewed the child executable entry and diagnostic shutdown fixture against production diagnostics and the launching tests.

#### PTA-005 · P2 · Replace private reflection in the diagnostics child host

**Evidence.** The host chooses a `MainWindow` constructor by parameter count and type, creates a settings store via reflection, detaches a handler by name, and invokes private diagnostic methods by name. A signature change can compile successfully and then break the subprocess fixture at runtime. The fixture's result also reads `SamplingTask` reflectively even though it is already internal. [DiagnosticHost.cs:102](../../tests/WinMon.AppExitHost/DiagnosticHost.cs#L102), [DiagnosticHost.cs:139](../../tests/WinMon.AppExitHost/DiagnosticHost.cs#L139), [MainWindow.Internal.cs:220](../../src/WinMon/MainWindow.Internal.cs#L220), [MonitoringInternals.cs:3](../../src/WinMon/Monitoring/MonitoringInternals.cs#L3)

**Simplification and benefit.** Grant the child host internal access using the existing friend-assembly pattern. Give it a narrow typed diagnostic entry that sets up the isolated window and calls the real diagnostic behavior. Use existing internal fixture state where available. Signature changes become compile-time failures, and the subprocess keeps its independent WPF lifetime.

**Effort.** About 1 day. **Regression risk.** Medium. Rerun the child-process cases for setup failure, recovery, write failure, and service diagnostics.

### WinMon.Cli.Tests

Audited. Reviewed command and model tests, integration boundaries, shared characterization fixtures, and terminal dependencies. Shared fixture sources cover the CLI's linked implementations and its own build variants. No supported finding.

### WinMon.CollectionSetup.Tests

Audited. Reviewed local setup, deployment, argument, request policy, and lifecycle test sources with their helper entry points. The cases cover the collection-specific compilation and native service boundary. No supported finding.

### WinMon.Mcp.Tests

Audited. Reviewed representative tool, protocol, lifecycle, shared parity, and package tests. Their representative data and fake-runtime setup exercise observable response and disclosure contracts. No separate finding. PTA-003 owns any fixture migration caused by the MCP change.

### WinMon.NetworkProbe.Tests

Audited. Reviewed network worker, socket workloads, ETW capture accounting, and report assertions. The focused project run passed 72 tests. No supported finding in the test project.

### WinMon.NetworkService.Tests

Audited. Reviewed service test sources for network routing, attribution, subscription lifecycle and wire behavior. Separate cases represent distinct service behaviors. No supported finding.

### WinMon.NetworkSetup.Tests

Audited. Reviewed setup, package, authorization, and transaction test sources, including linked package and log directory cases. The linked tests run against what this helper actually compiles. No supported finding.

### WinMon.SensorService.Tests

Audited. Reviewed local sensor provider, fake worker, named-pipe, timing, filtering, and recovery tests. Hardware fakes make native failure and watchdog conditions reproducible. No supported finding.

### WinMon.SensorSetup.Tests

Audited. Reviewed local and linked prerequisite, deployment, and policy cases. Linked cases verify the separately compiled sensor helper and its product-specific setup paths. No supported finding.

### WinMon.Tests

Audited. Reviewed representative WPF, live monitoring, archive, setup, shutdown, and tool-window fixtures, plus shared source and friend-assembly configuration.

#### PTA-006 · P2 · Drive WPF characterization tests through typed fixture entry points

**Evidence.** The tool-window tests use private field names to construct states and invoke private updates, including several reflection operations for a single stress-window scenario. The network-initialization tests similarly look up private MainWindow methods and fields. A rename can compile cleanly and break the test at runtime, and the tests can put related fields into a state that normal UI code cannot create as a unit. The app already provides named internal fixture members. [ToolWindowStateCharacterizationTests.cs:181](../../tests/WinMon.Tests/ToolWindowStateCharacterizationTests.cs#L181), [WindowNetworkInitializationCharacterizationTests.cs:133](../../tests/WinMon.Tests/WindowNetworkInitializationCharacterizationTests.cs#L133), [MainWindow.Internal.cs:14](../../src/WinMon/MainWindow.Internal.cs#L14)

**Simplification and benefit.** Prefer existing command, event, and state APIs for the covered behavior. Add narrowly scoped internal fixture entry points where tests need controlled setup, starting with the tool window and network initialization. Replace field-by-field writes with complete state transitions. This shortens tests and makes private implementation changes visible at build time.

**Effort.** About 1–2 days for the cited fixtures. Broader migration can be incremental. **Regression risk.** Medium. Preserve the assertions and each STA/dispatcher requirement while moving the setup.

### CpuTemperatureProbe

Audited. Reviewed argument bounds, provider startup, sample loop, process metrics, and shutdown. This standalone executable references the sensor service's provider.

#### PTA-007 · P3 · Reuse the current-process object for each temperature sample

**Evidence.** The loop creates and disposes a new `Process` instance for every sample, although all samples measure the probe itself. A 600-sample invocation repeats that work 600 times. [CpuTemperatureProbe.cs:13](../../tools/CpuTemperatureProbe.cs#L13), [CpuTemperatureProbe.cs:33](../../tools/CpuTemperatureProbe.cs#L33)

**Simplification and benefit.** Open one disposable process instance outside the loop and refresh process state at the measurement boundaries. This removes the per-iteration object and disposal overhead from a diagnostic that measures its own CPU and working set.

**Effort.** Under half a day. **Regression risk.** Low. Check the reported measurement fields and exit behavior on a sensor-equipped machine.

### WinMon.NetworkProbe

Audited. Reviewed ETW capture, workload orchestration, worker entry, output and accounting. The network workload tests cover real local socket transfers.

#### PTA-008 · P3 · Start the probe's TCP read without an extra thread-pool hop

**Evidence.** `TransferAsync` schedules the receiver through `Task.Run` even though the receive loop already awaits asynchronous socket reads. Each transfer adds a scheduled work item. The short scenario runs 32 transfers, and the load scenario repeats transfers during its timed window. [SocketWorkload.cs:39](../../tools/WinMon.NetworkProbe/SocketWorkload.cs#L39), [SocketWorkload.cs:52](../../tools/WinMon.NetworkProbe/SocketWorkload.cs#L52), [SocketWorkload.cs:132](../../tools/WinMon.NetworkProbe/SocketWorkload.cs#L132)

**Simplification and benefit.** Invoke the asynchronous receive method directly before the send loop and await it on completion. This removes the scheduler handoff while retaining concurrent draining and the same transfer checks.

**Effort.** Under half a day. **Regression risk.** Low. Verify loopback transfers, short payload accounting, and cancellation or early closure.

### WinMon.Performance

Audited. Reviewed benchmark entry, scenario construction, timing and allocation boundaries, native sampling and screenshot paths. Its reflection reaches a WPF framework member for the documented application-lifetime workaround. The harness uses typed internal calls into WinMon. No supported finding. [Program.cs:1006](../../tools/WinMon.Performance/Program.cs#L1006), [benchmark design](../design/STRUCTURE.md#L56)

## Additional packaging target findings

### WinMon desktop installer

Audited. Reviewed the x64 per-user Inno Setup project, app and optional service payloads, install and uninstall orchestration, and release and migration harnesses.

#### PTA-009 · P3 · Share the installer upgrade comparison

**Evidence.** All three scripts create their own numeric version parser and identical three-component comparison for the installer downgrade check. Only the registry record used to fetch the installed version varies. A policy change to how the three version components are compared needs the same edit in each script. [WinMon.iss:245](../../packaging/WinMon.iss#L245), [WinMon.Cli.iss:92](../../packaging/WinMon.Cli.iss#L92), [WinMon.Mcp.iss:100](../../packaging/WinMon.Mcp.iss#L100)

**Simplification and benefit.** Include one small Pascal Script comparison helper at compile time. Keep each installer's registry identity and install decisions local. This removes two copies and gives the version rule one implementation.

**Effort.** Half a day to 1 day. **Regression risk.** Medium. Some harnesses stage the installer script in an isolated folder. Stage the include with those scripts and verify upgrade, repair, and downgrade behavior across all three packages. [Test-InstallerMigration.ps1:26](../../tools/Test-InstallerMigration.ps1#L26), [Test-InstallerServices.ps1:19](../../tools/Test-InstallerServices.ps1#L19), [Test-ServiceUninstall.ps1:19](../../tools/Test-ServiceUninstall.ps1#L19)

### WinMon CLI installer

Audited. Reviewed the x64 per-user setup and CLI payload, optional PATH registration, migration and uninstall ownership. The shared version comparison is counted once in PTA-009. No separate finding.

### WinMon MCP installer

Audited. Reviewed the x64 per-user setup and server/plugin payload, client registration options and matching uninstall behavior. The shared version comparison is counted once in PTA-009. No separate finding.

### WinMon MSIX

Audited. Reviewed the manifest template, Store-build variant, MakeAppx invocation and the packaging guide. The x64 package targets Windows Desktop from build 17763 and stages the self-contained Store variant. Package identity and startup task settings serve deployment requirements. No supported finding. [AppxManifest.xml:9](../../packaging/msix/AppxManifest.xml#L9), [New-MsixPackage.ps1:60](../../tools/New-MsixPackage.ps1#L60), [MSIX build guide](../../packaging/msix/README.md#build)

## Cross-project findings

- **Shared archive cost.** PTA-001 removes a decoded buffer from two MonCore formats used by several entry points. PTA-002 removes a separate aggregation cost shared by the desktop and MCP. Both findings are owned by MonCore.
- **Composition layers and test access.** PTA-003 removes mirrors across the WinMon.Mcp and MonCore.Headless boundary. PTA-005 and PTA-006 apply the existing typed fixture convention to distinct consumers, the child process and the in-process WPF suite. The host lifecycle and WPF test isolation serve independent responsibilities.
- **Consolidate mechanics at the narrowest boundary.** PTA-004 shares desktop setup staging. PTA-009 shares a Pascal Script comparison at installer build time. The service helpers already share setup implementation through source links. They retain separately signed, product-specific entry points and compile-time behavior.

## Recommended remediation roadmap

### Quick wins

1. PTA-007 and PTA-008 remove per-iteration or per-transfer overhead from the two diagnostic probes. Use the smallest focused workload to confirm equivalent output and cancellation.
2. PTA-009 centralizes installer version comparison. Update the harnesses that stage their own script copies and exercise the three installer lifecycles.

### High-value simplifications

1. PTA-001 and PTA-002 remove independent archive costs. Start with the streaming readers, then measure the one-pass rollup on representative and maximum-size archives. Reuse the focused archive fixtures.
2. PTA-004 gives the network, collection, and sensor setup paths one staging implementation. Confirm the existing permission and output rules before taking the refactor into signed installer verification.

### Larger architectural improvements

1. PTA-003 makes Windows MCP tools consume the portable runtime directly. Keep start, stop, and disposal ownership in the host.
2. PTA-005 and PTA-006 make the diagnostics child host and the highest-friction WPF fixtures compile against typed seams. Migrate one fixture family at a time and preserve the assertions that verify isolation and shutdown.

## Audit coverage

### Project inventory and checklist

Every project in this table has a dedicated audited section above. **Windows / Store** means the project declares `net10.0-windows` normally and `net10.0-windows10.0.17763.0` under `StoreBuild=true`. **NUnit test stack** means Microsoft.NET.Test.Sdk 18.12.0, NUnit 4.6.1 and NUnit3TestAdapter 5.2.0. Listed dependencies emphasize direct project and package references. The project files also define source links, Windows Desktop framework dependencies, embedded resources, and conditional packaging as applicable.

| Project | In WinMon.sln | Target framework | Purpose and architecture | Main dependencies |
|---|---|---|---|---|
| [Consumer](../../packaging/shared-cli-mcp/consumer/Consumer.csproj) | Standalone | `net10.0` | Locked binary-package compatibility smoke | MonCore 3.4.1-macos.4, MonCore.Headless 0.1.0-preview.4, MonCore.Terminal 0.1.0-preview.4, MonCore.Mcp 0.1.0-preview.4 |
| [MonCore.Headless](../../src/MonCore.Headless/MonCore.Headless.csproj) | Yes | `net10.0` | Portable on-demand sampling, queries, capture, and archive reading | MonCore, MonCore package variant |
| [MonCore.Mcp](../../src/MonCore.Mcp/MonCore.Mcp.csproj) | Yes | `net10.0` | Portable MCP models, disclosure policy, and response budgeting | MonCore.Headless, ModelContextProtocol 2.4.0, MonCore.Headless package variant |
| [MonCore.Terminal](../../src/MonCore.Terminal/MonCore.Terminal.csproj) | Yes | `net10.0` | Portable CLI parsing, terminal layout, and live rendering | MonCore, Spectre.Console 0.57.2, System.CommandLine 2.0.15, MonCore package variant |
| [MonCore.Windows](../../src/MonCore.Windows/MonCore.Windows.csproj) | Yes | Windows / Store | Windows monitoring, service/IPC adapters, and archive integration | MonCore, MonCore.Headless, System.Management 10.0.15 |
| [MonCore](../../src/MonCore/MonCore.csproj) | Yes | `net10.0` | Portable monitoring models, sampling, reporting, and persistence | None declared |
| [WinMon.Cli](../../src/WinMon.Cli/WinMon.Cli.csproj) | Yes | Windows / Store | Windows command-line monitor, reports, watch, setup, and capture | MonCore.Windows, MonCore.Terminal, Spectre.Console 0.57.2, System.CommandLine 2.0.15 |
| [WinMon.CollectionService](../../src/WinMon.CollectionService/WinMon.CollectionService.csproj) | Yes | Windows / Store | Windows service for continuous sampling and committed archives | MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15 |
| [WinMon.CollectionSetup](../../src/WinMon.CollectionSetup/WinMon.CollectionSetup.csproj) | Yes | `net10.0-windows` | Elevated background collection setup and removal helper | Linked setup and Windows support sources |
| [WinMon.Mcp](../../src/WinMon.Mcp/WinMon.Mcp.csproj) | Yes | Windows / Store | Windows MCP stdio host and diagnostic tools | MonCore, MonCore.Headless, MonCore.Mcp, MonCore.Windows, ModelContextProtocol 2.4.0, Microsoft.Extensions.Hosting 10.0.15 |
| [WinMon.NetworkService](../../src/WinMon.NetworkService/WinMon.NetworkService.csproj) | Yes | Windows / Store | Windows ETW per-process network attribution service | MonCore.Windows, Microsoft.Diagnostics.Tracing.TraceEvent 3.2.8, System.ServiceProcess.ServiceController 10.0.15 |
| [WinMon.NetworkSetup](../../src/WinMon.NetworkSetup/WinMon.NetworkSetup.csproj) | Yes | `net10.0-windows` | Elevated network service setup and removal helper | Linked setup and Windows support sources |
| [WinMon.SensorService](../../src/WinMon.SensorService/WinMon.SensorService.csproj) | Yes | Windows / Store | Windows hardware sensor polling and IPC service | MonCore.Windows, LibreHardwareMonitorLib 0.9.6, System.ServiceProcess.ServiceController 10.0.15 |
| [WinMon.SensorSetup](../../src/WinMon.SensorSetup/WinMon.SensorSetup.csproj) | Yes | `net10.0-windows` | Elevated hardware sensor service setup and removal helper | Linked setup and Windows support sources |
| [WinMon](../../src/WinMon/WinMon.csproj) | Yes | Windows / Store | WPF desktop monitor, history, tray, and Ask AI | MonCore, MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15, TraceEvent 3.2.8 (non-Store) |
| [MonCore.Headless.Tests](../../tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj) | Yes | `net10.0` | Portable runtime, query, terminal, and MCP contract tests | MonCore.Headless, MonCore.Terminal, MonCore.Mcp, ModelContextProtocol 2.4.0, NUnit test stack |
| [MonCore.Tests](../../tests/MonCore.Tests/MonCore.Tests.csproj) | Yes | `net10.0` | Portable sampling, history, report, and persistence tests | MonCore, NUnit test stack |
| [MonCore.Windows.Tests](../../tests/MonCore.Windows.Tests/MonCore.Windows.Tests.csproj) | Yes | Windows / Store | Native collectors, service integration, archives, and Windows adapter tests | MonCore.Windows, WinMon.CollectionService, NUnit test stack |
| [WinMon.AppExitHost](../../tests/WinMon.AppExitHost/WinMon.AppExitHost.csproj) | Yes | Windows / Store | Child-process WPF shutdown and persistence fixture | WinMon |
| [WinMon.Cli.Tests](../../tests/WinMon.Cli.Tests/WinMon.Cli.Tests.csproj) | Yes | Windows / Store | CLI parsing, projections, formatting, and installation behavior tests | WinMon.Cli, NUnit test stack |
| [WinMon.CollectionSetup.Tests](../../tests/WinMon.CollectionSetup.Tests/WinMon.CollectionSetup.Tests.csproj) | Yes | `net10.0-windows` | Background collection setup, policy, and lifecycle tests | WinMon.CollectionSetup, NUnit test stack |
| [WinMon.Mcp.Tests](../../tests/WinMon.Mcp.Tests/WinMon.Mcp.Tests.csproj) | Yes | Windows / Store | MCP tool, serialization, and stdio integration tests | WinMon.Mcp, NUnit test stack |
| [WinMon.NetworkProbe.Tests](../../tests/WinMon.NetworkProbe.Tests/WinMon.NetworkProbe.Tests.csproj) | Yes | `net10.0-windows` | Network probe parsing, aggregation, and output tests | WinMon.NetworkProbe, NUnit test stack |
| [WinMon.NetworkService.Tests](../../tests/WinMon.NetworkService.Tests/WinMon.NetworkService.Tests.csproj) | Yes | Windows / Store | ETW attribution, recording, and network service tests | WinMon.NetworkService, NUnit test stack |
| [WinMon.NetworkSetup.Tests](../../tests/WinMon.NetworkSetup.Tests/WinMon.NetworkSetup.Tests.csproj) | Yes | `net10.0-windows` | Network helper argument, package, and install policy tests | WinMon.NetworkSetup, NUnit test stack |
| [WinMon.SensorService.Tests](../../tests/WinMon.SensorService.Tests/WinMon.SensorService.Tests.csproj) | Yes | Windows / Store | Sensor filtering, hardware contracts, and service tests | WinMon.SensorService, NUnit test stack |
| [WinMon.SensorSetup.Tests](../../tests/WinMon.SensorSetup.Tests/WinMon.SensorSetup.Tests.csproj) | Yes | `net10.0-windows` | Sensor helper prerequisite, package, and lifecycle tests | WinMon.SensorSetup, NUnit test stack |
| [WinMon.Tests](../../tests/WinMon.Tests/WinMon.Tests.csproj) | Yes | Windows / Store | WPF and desktop application behavior tests | WinMon, WinMon.SensorSetup, WinMon.AppExitHost, NUnit test stack |
| [CpuTemperatureProbe](../../tools/CpuTemperatureProbe/CpuTemperatureProbe.csproj) | Standalone | `net10.0-windows` | Standalone sensor comparison and CPU temperature diagnostic | WinMon.SensorService |
| [WinMon.NetworkProbe](../../tools/WinMon.NetworkProbe/WinMon.NetworkProbe.csproj) | Yes | `net10.0-windows` | Standalone ETW versus adapter traffic diagnostic | Microsoft.Diagnostics.Tracing.TraceEvent 3.2.8 |
| [WinMon.Performance](../../tools/WinMon.Performance/WinMon.Performance.csproj) | Standalone | Windows / Store | WPF sampling, frame rendering, and persistence benchmark | WinMon |

### Scope and verification

- Reconciled tracked project and solution files against a filesystem inventory and against the audit sections. Read the root [AGENTS.md](../../AGENTS.md). No nested instruction file applied within the audited checkout. Reviewed the repository README, development and release guides, project files, solution, SDK pin, entry points, representative tests, and executable packaging inputs.
- The inventory covers the maintained checkout. Ignored `artifacts/` and `.artifacts/` contain release snapshots, disposable measurement projects, and separate Git worktrees. Generated `bin/` and `obj/` trees, WPF temporary assembly projects matching `*_wpftmp.csproj`, and tool caches were also excluded. The checked-in package consumer is covered. Its binary feed was inspected through the package references, lockfile, and handoff documentation.
- Every project received a source review. Large desktop, CLI, MCP, and test trees were sampled around entry points, data and lifecycle boundaries, and evidence for each recommendation. Unrelated controls, every test case, generated strings, binary internals, and third-party implementation sources were outside that depth of review.
- Focused tests passed for the archive selection in `MonCore.Tests` (71) and `WinMon.NetworkProbe.Tests` (72). The audit did not run the full verification suite, Store build, native/elevated capture, physical-sensor tests, installer/MSIX lifecycle, or live WPF smoke. The proposed changes were reviewed statically. No implementation or configuration edits were made for the audit.
- Shared findings are counted once under the owning project or packaging target. Effort estimates are for implementation plus focused verification. The report contains no measured savings for the proposed changes.
