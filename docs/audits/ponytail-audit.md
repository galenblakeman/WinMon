# WinMon Ponytail Audit

## Executive summary

WinMon monitors a workstation through a WPF app, terminal commands and an MCP server. Its optional Windows services collect network, hardware and historical readings. The audit assumed one monitored Windows workstation, regular desktop and service sampling, on-demand diagnostic requests, and occasional developer or release-tool runs.

**36 of 36 targets audited.** The repository contains 28 projects in [WinMon.sln](../../WinMon.sln), three standalone project files and one file-based .NET application. The review also covered the three Inno Setup installers and the MSIX build.

| Scope | Discovered | Audited | P1 | P2 | P3 | Total |
|---|---:|---:|---:|---:|---:|---:|
| .NET projects and file-based applications | 32 | 32 | 0 | 2 | 4 | 6 |
| Packaging targets | 4 | 4 | 0 | 0 | 1 | 1 |
| **Combined** | **36** | **36** | **0** | **2** | **5** | **7** |

The largest user-facing opportunity is the repeated ownership scan in the Ask AI app-port query. The largest test simplification is to have the ETW probe fixtures assert the same snapshot the collector produces. Other opportunities remove repeated work from MCP metadata, the temperature probe and the detached chart benchmark, and bring duplicated probe and installer rules into one place.

The review used WinMon 6.4.5 at commit `5654d4efaa41` with the pinned and installed .NET SDK 10.0.405. Source line numbers refer to that snapshot. The original audit is available in Git at `60dc36e8:docs/audits/ponytail-audit.md`. The remediation record tracks the resolutions for both audits. [Remediation record](ponytail-remediation.md)

## Project summary

| Project | P1 | P2 | P3 | Total | Status |
|---|---:|---:|---:|---:|---|
| Consumer | 0 | 0 | 0 | 0 | Audited |
| CpuTemperatureProbe | 0 | 0 | 0 | 0 | Audited |
| MonCore | 0 | 0 | 0 | 0 | Audited |
| MonCore.Headless | 0 | 0 | 0 | 0 | Audited |
| MonCore.Headless.Tests | 0 | 0 | 0 | 0 | Audited |
| MonCore.Mcp | 0 | 0 | 1 | 1 | Audited |
| MonCore.Terminal | 0 | 0 | 0 | 0 | Audited |
| MonCore.Tests | 0 | 0 | 0 | 0 | Audited |
| MonCore.Windows | 0 | 0 | 0 | 0 | Audited |
| MonCore.Windows.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon | 0 | 1 | 0 | 1 | Audited |
| WinMon.AppExitHost | 0 | 0 | 0 | 0 | Audited |
| WinMon.Cli | 0 | 0 | 0 | 0 | Audited |
| WinMon.Cli.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionService | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Mcp | 0 | 0 | 0 | 0 | Audited |
| WinMon.Mcp.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkProbe | 0 | 0 | 1 | 1 | Audited |
| WinMon.NetworkProbe.Tests | 0 | 1 | 0 | 1 | Audited |
| WinMon.NetworkService | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkService.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Performance | 0 | 0 | 1 | 1 | Audited |
| WinMon.SensorService | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorService.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Tests | 0 | 0 | 0 | 0 | Audited |
| TemperatureProbe | 0 | 0 | 1 | 1 | Audited |
| WinMon desktop installer | 0 | 0 | 1 | 1 | Audited |
| WinMon CLI installer | 0 | 0 | 0 | 0 | Audited |
| WinMon MCP installer | 0 | 0 | 0 | 0 | Audited |
| WinMon MSIX | 0 | 0 | 0 | 0 | Audited |
| **Total** | **0** | **2** | **5** | **7** | **36 audited** |

## Detailed findings by project

**Targets.** P is `net10.0`. W is `net10.0-windows`. W/S adds the conditional `net10.0-windows10.0.17763.0` Store build target. I is Inno Setup for Windows x64. M is MSIX for Windows Desktop x64 with a minimum OS version of 10.0.17763.0. The NUnit stack is Microsoft.NET.Test.Sdk 18.12.0, NUnit 4.6.1 and NUnit3TestAdapter 5.2.0.

### Consumer

Locked NuGet consumer fixture. Checked the executable’s use of all four packages and the local-feed validation path. [Project or build entry](../../packaging/shared-cli-mcp/consumer/Consumer.csproj)

**Target** P. **Direct dependencies or build inputs** MonCore 3.4.1-macos.4, MonCore.Headless, MonCore.Terminal and MonCore.Mcp 0.1.0-preview.4.

No supported finding.

### CpuTemperatureProbe

Console hardware diagnostic. Reviewed backend selection, sampling, CSV output and process reuse. [Project or build entry](../../tools/CpuTemperatureProbe/CpuTemperatureProbe.csproj)

**Target** W. **Direct dependencies or build inputs** WinMon.SensorService.

No supported finding.

### MonCore

Portable monitoring types, sampling session, rolling usage, history and archive I/O. Traced frame publication and restore paths, including decode limits, archive compatibility and the restart deadline. [Project or build entry](../../src/MonCore/MonCore.csproj)

**Target** P. **Direct dependencies or build inputs** .NET base libraries.

No supported finding.

### MonCore.Headless

Portable runtime, observation queries, reports and incident capture. Checked CLI and MCP consumers of the shared session and bounded query paths. [Project or build entry](../../src/MonCore.Headless/MonCore.Headless.csproj)

**Target** P. **Direct dependencies or build inputs** MonCore project or pinned package during package builds.

No supported finding.

### MonCore.Headless.Tests

Portable tests for the headless lifecycle, reporting, transport contracts and shared terminal and MCP surfaces. Reviewed scheduler fakes and compatibility tests. [Project or build entry](../../tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj)

**Target** P. **Direct dependencies or build inputs** NUnit stack, MonCore.Headless, MonCore.Terminal, MonCore.Mcp, ModelContextProtocol 2.4.0.

No supported finding.

### MonCore.Mcp

Portable MCP envelopes, metadata projection and response budgets. Traced process and resource projection through the Windows host and portable boundary tests. [Project or build entry](../../src/MonCore.Mcp/MonCore.Mcp.csproj)

**Target** P. **Direct dependencies or build inputs** MonCore.Headless project or pinned package during package builds, ModelContextProtocol 2.4.0.

#### PTA-2026-03 · P3 · Return clean metadata strings directly

**Evidence.** `McpText.Safe` copies the bounded span into a string and runs a filtered character concatenation. It does both for ordinary names under 512 characters that contain no controls. A `list_processes` response repeats this work for every name, and optionally for each parent name. [src/MonCore.Mcp/McpObservationModels.cs#L57](../../src/MonCore.Mcp/McpObservationModels.cs#L57), [src/MonCore.Mcp/McpObservationModels.cs#L75](../../src/MonCore.Mcp/McpObservationModels.cs#L75), [src/MonCore.Mcp/McpObservationModels.cs#L155](../../src/MonCore.Mcp/McpObservationModels.cs#L155), [tests/MonCore.Headless.Tests/TransportBoundaryTests.cs#L13](../../tests/MonCore.Headless.Tests/TransportBoundaryTests.cs#L13)

**Simplification.** Scan the bounded span for controls. Return the input for a clean, untruncated string, and copy the bounded span directly if it only needs truncation. Keep the existing truncate-before-filter order, surrogate-boundary handling and `char.IsControl` semantics.

**Expected benefit.** Removes string reconstruction and iterator work from the common process and hardware metadata path. Allocation savings are unmeasured.

**Effort.** 1–2 hours. **Regression risk.** Low. Check clean, control-containing, over-limit and surrogate-boundary inputs using the portable transport tests.

### MonCore.Terminal

Portable terminal formatting, chart, navigation and command primitives. Verified active CLI use of terminal input and presentation code. [Project or build entry](../../src/MonCore.Terminal/MonCore.Terminal.csproj)

**Target** P. **Direct dependencies or build inputs** MonCore project or pinned package during package builds, Spectre.Console 0.57.2, System.CommandLine 2.0.15.

No supported finding.

### MonCore.Tests

Portable session, history, retention and archive tests. Reviewed fake frame sources, archive compatibility and ledger cases. [Project or build entry](../../tests/MonCore.Tests/MonCore.Tests.csproj)

**Target** P. **Direct dependencies or build inputs** NUnit stack, MonCore.

No supported finding.

### MonCore.Windows

Windows sampling and interoperability library. Traced native resource, process and network sources into frame publication. The periodic ping dispatch stays outside the sampler pending evidence that moving native startup onto the sampling path is safe. [Project or build entry](../../src/MonCore.Windows/MonCore.Windows.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore, MonCore.Headless, System.Management 10.0.15.

No supported finding.

### MonCore.Windows.Tests

Windows adapter and background-collection tests. Reviewed fake native calls, network sampling, checkpoints, recovery and locking. [Project or build entry](../../tests/MonCore.Windows.Tests/MonCore.Windows.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, MonCore.Windows, WinMon.CollectionService.

No supported finding.

### WinMon

WPF desktop monitor. Traced application startup, representative view updates, preferences, Ask AI live reads and chat persistence. [Project or build entry](../../src/WinMon/WinMon.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore, MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15, TraceEvent 3.2.8 in standard builds.

#### PTA-2026-01 · P2 · Index app-port owners once per request

**Evidence.** Every connection scans the full array of matched processes until it finds a compatible PID and lifetime. The Ask AI command captures a live connection frame before filtering it. With 10,000 endpoint rows and 100 matched processes, rows with unrelated PIDs alone can drive close to one million comparisons. The 20-port display cap applies after this work. [src/WinMon/Ai/AiAppPorts.cs#L41](../../src/WinMon/Ai/AiAppPorts.cs#L41), [src/WinMon/Ai/AiAppPorts.cs#L61](../../src/WinMon/Ai/AiAppPorts.cs#L61), [src/WinMon/MainWindow.AskAiReadings.cs#L282](../../src/WinMon/MainWindow.AskAiReadings.cs#L282), [tests/WinMon.Tests/AiAppPortsTests.cs#L20](../../tests/WinMon.Tests/AiAppPortsTests.cs#L20)

**Simplification.** Index the matched processes by PID once. Check creation ticks only among candidates for that PID. Keep the current behavior when one side lacks a usable creation time and when the same PID has several candidates.

**Expected benefit.** Changes the full-owner scan into a lookup per endpoint plus checks for that PID. Reduces CPU work for busy machines and apps with many processes.

**Effort.** 1–2 hours. **Regression risk.** Low to medium. Extend the existing app-port tests with repeated PIDs, missing ticks and many unrelated endpoints.

### WinMon.AppExitHost

Child WPF process for shutdown and diagnostic acceptance. Reviewed typed fixture access, process isolation and sampling shutdown. [Project or build entry](../../tests/WinMon.AppExitHost/WinMon.AppExitHost.csproj)

**Target** W/S. **Direct dependencies or build inputs** WinMon.

No supported finding.

### WinMon.Cli

Windows CLI for interactive terminal views, one-shot reports and unattended capture. Traced composition of Windows readers with shared terminal and headless features. [Project or build entry](../../src/WinMon.Cli/WinMon.Cli.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore.Windows, MonCore.Terminal, Spectre.Console 0.57.2, System.CommandLine 2.0.15, linked desktop setup, update and formatting source.

No supported finding.

### WinMon.Cli.Tests

CLI command, output, capture and terminal tests. Reviewed lifecycle and retention fixtures plus terminal chart and presentation checks. [Project or build entry](../../tests/WinMon.Cli.Tests/WinMon.Cli.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, WinMon.Cli.

No supported finding.

### WinMon.CollectionService

Windows service that samples and saves rolling history and minute archives. Traced checkpoint scheduling, serialized writes, shutdown and recovery, with tests in MonCore.Windows.Tests. [Project or build entry](../../src/WinMon.CollectionService/WinMon.CollectionService.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15.

No supported finding.

### WinMon.CollectionSetup

Self-contained Native AOT setup helper for collection. Reviewed the linked setup transaction, install and removal paths and collection-specific data handling. [Project or build entry](../../src/WinMon.CollectionSetup/WinMon.CollectionSetup.csproj)

**Target** W. **Direct dependencies or build inputs** Linked WinMon.NetworkSetup and MonCore.Windows source, win-x64.

No supported finding.

### WinMon.CollectionSetup.Tests

Collection setup protocol, service configuration, rollback, ACL and legacy recovery coverage. Reviewed transaction and recovery fixtures. [Project or build entry](../../tests/WinMon.CollectionSetup.Tests/WinMon.CollectionSetup.Tests.csproj)

**Target** W. **Direct dependencies or build inputs** NUnit stack, WinMon.CollectionSetup.

No supported finding.

### WinMon.Mcp

Windows MCP server over standard I/O. Traced tool registration, sampling lifetime, live and recorded reads and bounded response projection. [Project or build entry](../../src/WinMon.Mcp/WinMon.Mcp.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore, MonCore.Headless, MonCore.Mcp, MonCore.Windows, ModelContextProtocol 2.4.0, Microsoft.Extensions.Hosting 10.0.15, linked desktop capture, update and resource source.

No supported finding.

### WinMon.Mcp.Tests

Tests for MCP tool contracts, history, failures, output size and field disclosure. Reviewed representative protocol and projection fixtures. [Project or build entry](../../tests/WinMon.Mcp.Tests/WinMon.Mcp.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, WinMon.Mcp.

No supported finding.

### WinMon.NetworkProbe

Development ETW probe with a loopback worker. Traced scenario selection, the worker protocol, byte accounting, loss counters and capture cleanup. [Project or build entry](../../tools/WinMon.NetworkProbe/WinMon.NetworkProbe.csproj)

**Target** W. **Direct dependencies or build inputs** TraceEvent 3.2.8.

#### PTA-2026-05 · P3 · Define each traffic scenario once

**Evidence.** The worker infers IP family, protocol and workload from substrings in fixed scenario names. The capture process separately infers family and protocol from those same strings when draining phase bytes and validating totals. The tests implement another version of the name decoding to calculate expected payload sizes. A new name can change which traffic runs or how results are grouped even when the visible scenario list is updated. [tools/WinMon.NetworkProbe/SocketWorkload.cs#L9](../../tools/WinMon.NetworkProbe/SocketWorkload.cs#L9), [tools/WinMon.NetworkProbe/SocketWorkload.cs#L29](../../tools/WinMon.NetworkProbe/SocketWorkload.cs#L29), [tools/WinMon.NetworkProbe/Program.cs#L147](../../tools/WinMon.NetworkProbe/Program.cs#L147), [tools/WinMon.NetworkProbe/Program.cs#L157](../../tools/WinMon.NetworkProbe/Program.cs#L157), [tests/WinMon.NetworkProbe.Tests/SocketWorkloadTests.cs#L34](../../tests/WinMon.NetworkProbe.Tests/SocketWorkloadTests.cs#L34)

**Simplification.** Use one internal table keyed by the existing scenario name with explicit protocol, address family and workload kind. Keep the worker command strings, ordering and JSON names. Retain independent expected byte counts in tests so the table cannot make the same error in production and assertions.

**Expected benefit.** Removes the repeated naming grammar and makes workload changes explicit in one place.

**Effort.** 2–4 hours. **Regression risk.** Low. The worker command characterization and result validation tests cover names, order, unknown commands and phase totals.

### WinMon.NetworkProbe.Tests

Tests for probe startup, worker commands, accounting and final results. Reviewed the passive native fixture and independent byte expectations. [Project or build entry](../../tests/WinMon.NetworkProbe.Tests/WinMon.NetworkProbe.Tests.csproj)

**Target** W. **Direct dependencies or build inputs** NUnit stack, WinMon.NetworkProbe.

#### PTA-2026-02 · P2 · Use the production projection to assert passive ETW accounting

**Evidence.** `PassiveCapture` calls the private callback through reflection, then rebuilds the capture snapshot by reading the private lock, ledger, counters and checked-payload set through field names. Production already projects these fields under its lock. A field rename breaks the fixture at runtime, and a field wired incorrectly in the production projection can escape the passive cases because they test their own copy. [tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs#L203](../../tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs#L203), [tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs#L219](../../tests/WinMon.NetworkProbe.Tests/NetworkCaptureAccountingCharacterizationTests.cs#L219), [tools/WinMon.NetworkProbe/NetworkCapture.cs#L148](../../tools/WinMon.NetworkProbe/NetworkCapture.cs#L148), [tools/WinMon.NetworkProbe/NetworkCapture.cs#L165](../../tools/WinMon.NetworkProbe/NetworkCapture.cs#L165), [tools/WinMon.NetworkProbe/WinMon.NetworkProbe.csproj#L13](../../tools/WinMon.NetworkProbe/WinMon.NetworkProbe.csproj#L13)

**Simplification.** Use the existing friend assembly to invoke the internal callback and an internal snapshot projection that accepts the explicit timestamp and loss totals it already consumes. Keep the normal snapshot path reading live loss counters. Retain the separate pinned TraceEvent packet fixture and the inactive-session check.

**Expected benefit.** Deletes the test-only accounting record and most first-party field reflection. Runs the same projection under passive tests and native capture.

**Effort.** 2–4 hours. **Regression risk.** Low to medium. Preserve assertions for source inactivity, concurrent accounting, payload PID checks and the test that queries loss before a native session exists.

### WinMon.NetworkService

Windows ETW service. Traced callbacks into the bounded lifetime and traffic ledger, process ownership reconciliation, subscription and cleanup. [Project or build entry](../../src/WinMon.NetworkService/WinMon.NetworkService.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore.Windows, TraceEvent 3.2.8, System.ServiceProcess.ServiceController 10.0.15.

No supported finding.

### WinMon.NetworkService.Tests

Tests for ETW callbacks, bounded ledger, collector and client lifecycle and named-pipe behavior. Reviewed native fakes and fault cases. [Project or build entry](../../tests/WinMon.NetworkService.Tests/WinMon.NetworkService.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, WinMon.NetworkService.

No supported finding.

### WinMon.NetworkSetup

Self-contained Native AOT setup executable. Traced the handshake, package acceptance, setup transaction and commit or rollback. [Project or build entry](../../src/WinMon.NetworkSetup/WinMon.NetworkSetup.csproj)

**Target** W. **Direct dependencies or build inputs** Linked MonCore.Windows source, win-x64.

No supported finding.

### WinMon.NetworkSetup.Tests

Tests for setup handshakes, package validation, authorization, rollback and Windows Service Control Manager integration. [Project or build entry](../../tests/WinMon.NetworkSetup.Tests/WinMon.NetworkSetup.Tests.csproj)

**Target** W. **Direct dependencies or build inputs** NUnit stack, WinMon.NetworkSetup.

No supported finding.

### WinMon.Performance

WPF performance harness. Reviewed the default and isolated workload dispatch, live/native sampling, fixture history, chart renders, memory and result capture. [Project or build entry](../../tools/WinMon.Performance/WinMon.Performance.csproj)

**Target** W/S. **Direct dependencies or build inputs** WinMon, win-x64.

#### PTA-2026-06 · P3 · Start the detached chart benchmark before dashboard setup

**Evidence.** `--metric-brush-only` opens a dashboard, starts and stops its native sampling, builds 600 synthetic frames, and refreshes the window before measuring fixed chart draws. The measured branch creates its own 120 observations and a detached graph with local brushes. It uses the application resources and thread timer, but never reads the dashboard’s generated history. [tools/WinMon.Performance/Program.cs#L38](../../tools/WinMon.Performance/Program.cs#L38), [tools/WinMon.Performance/Program.cs#L48](../../tools/WinMon.Performance/Program.cs#L48), [tools/WinMon.Performance/Program.cs#L111](../../tools/WinMon.Performance/Program.cs#L111), [tools/WinMon.Performance/Program.cs#L131](../../tools/WinMon.Performance/Program.cs#L131), [tools/WinMon.Performance/Program.cs#L349](../../tools/WinMon.Performance/Program.cs#L349), [docs/DEVELOPMENT.md#L691](../../docs/DEVELOPMENT.md#L691)

**Simplification.** Move the detached mode ahead of `MainWindow` creation and desktop fixture setup once the app resources and thread timing are initialized. Keep the fixed inputs, warm-up, draw checks and PNG export. Preserve the order of the normal full benchmark.

**Expected benefit.** Removes desktop setup and native collector work from the isolated chart run and makes its dependencies explicit.

**Effort.** Half a day. **Regression risk.** Medium. Compare scenario IDs, image hashes and timing behavior before adopting the simplified harness for performance comparisons.

### WinMon.SensorService

Windows hardware-reading service. Traced library access, collector watchdog, selected readings and protected subscription. [Project or build entry](../../src/WinMon.SensorService/WinMon.SensorService.csproj)

**Target** W/S. **Direct dependencies or build inputs** MonCore.Windows, LibreHardwareMonitorLib 0.9.6, System.ServiceProcess.ServiceController 10.0.15.

No supported finding.

### WinMon.SensorService.Tests

Tests for native sensor provider, watchdog, failure isolation and subscription behavior. Reviewed lifecycle and timeout fakes. [Project or build entry](../../tests/WinMon.SensorService.Tests/WinMon.SensorService.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, WinMon.SensorService.

No supported finding.

### WinMon.SensorSetup

Self-contained Native AOT sensor setup helper. Reviewed shared setup sources, sensor specialization and the optional embedded PawnIO prerequisite. [Project or build entry](../../src/WinMon.SensorSetup/WinMon.SensorSetup.csproj)

**Target** W. **Direct dependencies or build inputs** Linked WinMon.NetworkSetup and MonCore.Windows source, optional pinned PawnIO payload, win-x64.

No supported finding.

### WinMon.SensorSetup.Tests

Tests for sensor specialization, prerequisite checks and linked shared setup cases. Confirmed the result tooling accounts for shared fixtures compiled twice. [Project or build entry](../../tests/WinMon.SensorSetup.Tests/WinMon.SensorSetup.Tests.csproj)

**Target** W. **Direct dependencies or build inputs** NUnit stack, WinMon.SensorSetup, linked WinMon.NetworkSetup.Tests fixtures.

No supported finding.

### WinMon.Tests

Desktop NUnit tests. Reviewed typed WPF fixtures, preference compatibility, Ask AI and port ownership cases, and the separate exit host. [Project or build entry](../../tests/WinMon.Tests/WinMon.Tests.csproj)

**Target** W/S. **Direct dependencies or build inputs** NUnit stack, WinMon, WinMon.SensorSetup, WinMon.AppExitHost.

No supported finding.

### TemperatureProbe

Standalone single-file console probe for processor, thermal zone and GPU readings. Followed the sample loop, optional load, CSV and post-run statistics. [Project or build entry](../../tools/TemperatureProbe.cs)

**Target** W. **Direct dependencies or build inputs** Windows PDH, D3DKMT and power APIs via interop.

#### PTA-2026-04 · P3 · Read processor power once per CSV row

**Evidence.** Three CPU clock columns each call `Power.Read`, and effective MHz can call it a fourth time. Each call allocates a processor array and fills it using `CallNtPowerInformation`. When clocks are changing under the probe’s load phase, related fields in the same row come from different native reads. The same PDH performance counter is also read twice. [tools/TemperatureProbe.cs#L63](../../tools/TemperatureProbe.cs#L63), [tools/TemperatureProbe.cs#L85](../../tools/TemperatureProbe.cs#L85), [tools/TemperatureProbe.cs#L236](../../tools/TemperatureProbe.cs#L236)

**Simplification.** Capture one power array and one performance-counter value after each `pdh.Collect`. Derive average, maximum, minimum limit and effective MHz from those values, preserving blank cells when data is unavailable.

**Expected benefit.** Reduces the number of power queries from three or four per row to one and gives each row one consistent processor snapshot.

**Effort.** 1–2 hours. **Regression risk.** Low. Compare CSV columns and blank values for an idle and a loaded run.

### WinMon desktop installer

Desktop setup and removal. Reviewed release compilation, optional services, destination checks and upgrade and uninstall flow. [Project or build entry](../../packaging/WinMon.iss)

**Target** I. **Direct dependencies or build inputs** Inno Setup 6.7.3, staged desktop and optional signed service payloads.

#### PTA-2026-07 · P3 · Share identical installer directory predicates

**Evidence.** The desktop, CLI and MCP installers each define the same case-insensitive directory comparison and reparse-point walk. A maintenance edit to either predicate has three copies to keep in sync. The scripts already share version comparison through an include. [packaging/WinMon.iss#L214](../../packaging/WinMon.iss#L214), [packaging/WinMon.Cli.iss#L64](../../packaging/WinMon.Cli.iss#L64), [packaging/WinMon.Mcp.iss#L72](../../packaging/WinMon.Mcp.iss#L72), [packaging/WinMon.iss#L245](../../packaging/WinMon.iss#L245), [tools/Test-InstallerMigration.ps1#L27](../../tools/Test-InstallerMigration.ps1#L27), [tools/Test-InstallerServices.ps1#L20](../../tools/Test-InstallerServices.ps1#L20), [tools/Test-ServiceUninstall.ps1#L20](../../tools/Test-ServiceUninstall.ps1#L20)

**Simplification.** Move the identical predicates, their constants and interop declaration into one Inno include. Keep each installer’s separate product registrations, conflicting-file rules and checks at both validation points. Copy the include into the staged migration and service test builds.

**Expected benefit.** One implementation of the common path checks and fewer duplicate lines across the three scripts.

**Effort.** 2–4 hours. **Regression risk.** Medium because it affects all three installers. Compile all three and exercise the focused migration and service installer fixtures after the change.

### WinMon CLI installer

CLI setup, owned PATH changes and migration. Reviewed product directory checks, downgrade handling and cleanup. [Project or build entry](../../packaging/WinMon.Cli.iss)

**Target** I. **Direct dependencies or build inputs** Inno Setup 6.7.3, staged CLI publish.

No supported finding.

### WinMon MCP installer

MCP setup and optional client registration. Reviewed product directory checks, registration and uninstall ownership. [Project or build entry](../../packaging/WinMon.Mcp.iss)

**Target** I. **Direct dependencies or build inputs** Inno Setup 6.7.3, staged MCP publish and plugin.

No supported finding.

### WinMon MSIX

Store packaging. Reviewed the Store publish variant, staged manifest and assets, package validation and submission checks. [Project or build entry](../../packaging/msix/AppxManifest.xml)

**Target** M. **Direct dependencies or build inputs** Windows SDK MakeAppx, win-x64 WinMon Store publish.

No supported finding.

## Cross-project findings

- **Use each transport's existing contract at one boundary.** The probe worker and host can share scenario metadata and preserve their string protocol. Its accounting tests can use the production snapshot projection while retaining independent assertions and synthetic ETW inputs. These are separate changes to scenario dispatch and snapshot testing. [PTA-2026-05](#pta-2026-05--p3--define-each-traffic-scenario-once), [PTA-2026-02](#pta-2026-02--p2--use-the-production-projection-to-assert-passive-etw-accounting)
- **Share identical installer checks at their current build boundary.** Move the directory predicates into one include. The existing Native AOT setup helpers already share source and retain product-specific deployment, rollback and authorization contracts. [PTA-2026-07](#pta-2026-07--p3--share-identical-installer-directory-predicates), [WinMon.CollectionSetup.csproj](../../src/WinMon.CollectionSetup/WinMon.CollectionSetup.csproj), [WinMon.SensorSetup.csproj](../../src/WinMon.SensorSetup/WinMon.SensorSetup.csproj)
- **Scope work to the data the consumer needs.** The desktop endpoint filter, MCP string projection, temperature CSV sample and detached WPF benchmark each repeat or initialize work that their output can avoid. Their different ownership and output contracts favor small changes in each existing project.

## Recommended remediation roadmap

### 1. Quick wins

- **PTA-2026-03.** Add the clean-string path to MCP projection. Check bounded text behavior and allocation on a representative process response.
- **PTA-2026-04.** Capture one processor-power sample for each temperature CSV row. Check the existing output columns with and without optional counters.

### 2. High-value simplifications

- **PTA-2026-01.** Index app-port owners by PID. Cover PID reuse and frames with many unrelated endpoints.
- **PTA-2026-02.** Use the real snapshot projection in the passive probe tests. Keep the native loss and pinned packet fixtures.

### 3. Larger architectural improvements

- **PTA-2026-05.** Centralize the probe’s scenario metadata while keeping worker commands and JSON stable.
- **PTA-2026-06.** Separate detached chart workload setup from dashboard and collector setup. Verify the benchmark output and images before using its results for comparisons.
- **PTA-2026-07.** Share the installer predicates and update staged compiler fixtures together to cover all product installers.

## Audit coverage

Each checked entry has an inventory record, source or build-entry review, usage or dependency review, and a findings disposition.

- [x] [Consumer](../../packaging/shared-cli-mcp/consumer/Consumer.csproj) · Standalone
- [x] [CpuTemperatureProbe](../../tools/CpuTemperatureProbe/CpuTemperatureProbe.csproj) · Standalone
- [x] [MonCore](../../src/MonCore/MonCore.csproj) · Solution
- [x] [MonCore.Headless](../../src/MonCore.Headless/MonCore.Headless.csproj) · Solution
- [x] [MonCore.Headless.Tests](../../tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj) · Solution
- [x] [MonCore.Mcp](../../src/MonCore.Mcp/MonCore.Mcp.csproj) · Solution
- [x] [MonCore.Terminal](../../src/MonCore.Terminal/MonCore.Terminal.csproj) · Solution
- [x] [MonCore.Tests](../../tests/MonCore.Tests/MonCore.Tests.csproj) · Solution
- [x] [MonCore.Windows](../../src/MonCore.Windows/MonCore.Windows.csproj) · Solution
- [x] [MonCore.Windows.Tests](../../tests/MonCore.Windows.Tests/MonCore.Windows.Tests.csproj) · Solution
- [x] [WinMon](../../src/WinMon/WinMon.csproj) · Solution
- [x] [WinMon.AppExitHost](../../tests/WinMon.AppExitHost/WinMon.AppExitHost.csproj) · Solution
- [x] [WinMon.Cli](../../src/WinMon.Cli/WinMon.Cli.csproj) · Solution
- [x] [WinMon.Cli.Tests](../../tests/WinMon.Cli.Tests/WinMon.Cli.Tests.csproj) · Solution
- [x] [WinMon.CollectionService](../../src/WinMon.CollectionService/WinMon.CollectionService.csproj) · Solution
- [x] [WinMon.CollectionSetup](../../src/WinMon.CollectionSetup/WinMon.CollectionSetup.csproj) · Solution
- [x] [WinMon.CollectionSetup.Tests](../../tests/WinMon.CollectionSetup.Tests/WinMon.CollectionSetup.Tests.csproj) · Solution
- [x] [WinMon.Mcp](../../src/WinMon.Mcp/WinMon.Mcp.csproj) · Solution
- [x] [WinMon.Mcp.Tests](../../tests/WinMon.Mcp.Tests/WinMon.Mcp.Tests.csproj) · Solution
- [x] [WinMon.NetworkProbe](../../tools/WinMon.NetworkProbe/WinMon.NetworkProbe.csproj) · Solution
- [x] [WinMon.NetworkProbe.Tests](../../tests/WinMon.NetworkProbe.Tests/WinMon.NetworkProbe.Tests.csproj) · Solution
- [x] [WinMon.NetworkService](../../src/WinMon.NetworkService/WinMon.NetworkService.csproj) · Solution
- [x] [WinMon.NetworkService.Tests](../../tests/WinMon.NetworkService.Tests/WinMon.NetworkService.Tests.csproj) · Solution
- [x] [WinMon.NetworkSetup](../../src/WinMon.NetworkSetup/WinMon.NetworkSetup.csproj) · Solution
- [x] [WinMon.NetworkSetup.Tests](../../tests/WinMon.NetworkSetup.Tests/WinMon.NetworkSetup.Tests.csproj) · Solution
- [x] [WinMon.Performance](../../tools/WinMon.Performance/WinMon.Performance.csproj) · Standalone
- [x] [WinMon.SensorService](../../src/WinMon.SensorService/WinMon.SensorService.csproj) · Solution
- [x] [WinMon.SensorService.Tests](../../tests/WinMon.SensorService.Tests/WinMon.SensorService.Tests.csproj) · Solution
- [x] [WinMon.SensorSetup](../../src/WinMon.SensorSetup/WinMon.SensorSetup.csproj) · Solution
- [x] [WinMon.SensorSetup.Tests](../../tests/WinMon.SensorSetup.Tests/WinMon.SensorSetup.Tests.csproj) · Solution
- [x] [WinMon.Tests](../../tests/WinMon.Tests/WinMon.Tests.csproj) · Solution
- [x] [TemperatureProbe](../../tools/TemperatureProbe.cs) · File-based
- [x] [WinMon desktop installer](../../packaging/WinMon.iss) · Packaging
- [x] [WinMon CLI installer](../../packaging/WinMon.Cli.iss) · Packaging
- [x] [WinMon MCP installer](../../packaging/WinMon.Mcp.iss) · Packaging
- [x] [WinMon MSIX](../../packaging/msix/AppxManifest.xml) · Packaging

**Reconciliation.** The 31 versioned project files match 28 solution entries and three standalone files. The standalone files are Consumer, CpuTemperatureProbe and WinMon.Performance. TemperatureProbe is separately runnable with file-based SDK directives. The three installer scripts and MSIX packaging script represent four distinct build targets. The shared Inno include and Claude Code registration assets were treated as dependencies of their consuming targets.

**Scope and exclusions.** The active checkout is the source of record. The applicable repository instructions came from the root [AGENTS.md](../../AGENTS.md). Ignored outputs, temporary probe projects, third-party toolchain examples, staged source copies under `artifacts`, and separate Git worktrees are excluded from the project count. The archived [CapturePerf.cs](../../handoff/shared-moncore/6.1.1-shared.2/CapturePerf.cs) was inspected as supporting benchmark evidence. It has no project manifest or runnable file-based dependency declaration in this checkout. Generated resource bodies, historical artifacts and vendored package internals were sampled only where they affected a reviewed call path.

**Verification and limitations.** Findings were checked against the active code, call sites, project references and relevant tests. The review focused on entry points, major runtime flows, and the source that supported or ruled out a finding. Individual method bodies and localization entries were sampled by feature and relevance. No tests, benchmark runs, native ETW or hardware runs, packaging builds, or deployments were required to establish these static findings. The expected savings are source-based estimates.

**Verdict.** Fix desktop port ownership lookup first, then remove redundant test projection code before extending the ETW probe.
