# WinMon Ponytail remediation

## December 21 follow-up audit

All seven findings from the [follow-up audit](ponytail-audit.md) were implemented in separate commits. Each was revalidated against `04544376` before editing. The focused runs passed 82 NUnit tests and covered the changed probe, benchmark and installer paths.

| Finding | Priority | Commit | Revalidation and resolution | Focused verification |
|---|---|---|---|---|
| PTA-2026-01 | P2 | `a2f729ad` | The Ask AI query still scanned every matched process for each endpoint. Index candidates by PID and preserve all creation-time rules. | `AiAppPortsTests` passed 9 tests, including repeated PIDs, missing ticks and 2,000 unrelated endpoints. |
| PTA-2026-02 | P2 | `7161dd6c` | The passive probe fixture still rebuilt the snapshot from private fields. Call the accounting callback and real snapshot projection through the existing friend assembly. | The combined probe run passed 55 tests, including passive accounting, concurrent callbacks and missing-session behavior. |
| PTA-2026-03 | P3 | `ac3f1bb1` | Text projection still copied and filtered clean names. Return clean strings directly and preserve the truncation, surrogate and control-character rules. | `TransportBoundaryTests` passed 18 tests. |
| PTA-2026-04 | P3 | `ef2fc4b4` | The file-based probe still queried processor power for each clock column. Sample power and the PDH performance counter once per CSV row. | Two-second idle and idle/load runs produced the expected CSV columns and clock readings. The host lacked the PDH processor-performance counter, so its derived column was checked for blank output. |
| PTA-2026-05 | P3 | `4d645178` | The worker, parent and test fixture still decoded scenario names separately. Use one workload table and explicit expected bytes in the test fixture. | The same 55-test probe run covered scenario names, order, worker commands, TCP and UDP loopback and phase totals. |
| PTA-2026-06 | P3 | `7682f144` | The detached chart run still created the dashboard and generated 600 unused frames. Apply the startup palette and render the detached graph before the dashboard and collector are created. | Release build passed. All seven cases matched the baseline raw pixels and PNGs. Five runs per harness measured median whole-run time of 12.415 s before and 8.196 s after. |
| PTA-2026-07 | P3 | `2a0f6c4f` | The three installers still had identical directory checks. Share them through an Inno include and stage it in the compiler fixtures. | All three installers compiled. Desktop passed eight compiler configurations and 19 simulated service scenarios. The separate uninstall harness passed. |

### Reproduction

Each filtered NUnit run had zero failures and zero skips. `NuGetAudit=false` was passed for these local restores because vulnerability feeds were unreachable. The test project options were confined to the invocations.

```powershell
dotnet test tests/WinMon.Tests/WinMon.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~AiAppPortsTests' -- NUnit.ExplicitMode=None
dotnet test tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --artifacts-path artifacts/ponytail-2026/mcp --filter 'FullyQualifiedName~TransportBoundaryTests' -- NUnit.ExplicitMode=None
dotnet test tests/WinMon.NetworkProbe.Tests/WinMon.NetworkProbe.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~NetworkCaptureAccountingCharacterizationTests|FullyQualifiedName~ProbeResultTests|FullyQualifiedName~SocketWorkloadTests|FullyQualifiedName~WorkerEntryCharacterizationTests' -- NUnit.ExplicitMode=None
dotnet run tools/TemperatureProbe.cs -m:1 -p:UseSharedCompilation=false -- 2 --no-load
dotnet run tools/TemperatureProbe.cs -m:1 -p:UseSharedCompilation=false -- 2
pwsh -NoProfile -File tools/Test-InstallerServices.ps1
pwsh -NoProfile -File tools/Test-ServiceUninstall.ps1
```

The CLI and MCP compile checks used Inno Setup 6.7.3 with temporary payloads under `artifacts/ponytail-2026/installer-compile`. The migration fixture's include staging was updated alongside the service and uninstall fixtures. Real migration, service installation and privileged ETW capture were outside this focused run.

The WPF benchmark comparison used the old and new `WinMon.Performance` executables with the same `WinMon.dll` and `--metric-brush-only --without-logging`. Matching scenario IDs, draw counts, raw pixels and PNG bytes verified that moving startup did not change the chart workload. The initial image comparison identified a network-scale label that used the application palette. The detached path now applies the normal startup palette before rendering. Paired results are in the [performance history](../PERFORMANCE-HISTORY.md).

## Original audit remediation

### Executive summary

All **9 original findings are fixed and committed**. The audit inventory contains 31 .NET projects and four additional packaging targets. Eight projects or targets owned findings. The other 27 were reconciled against the audit checklist and required no changes.

| Priority | Original | Fixed | Remaining |
|---|---:|---:|---:|
| P1 | 0 | 0 | 0 |
| P2 | 5 | 5 | 0 |
| P3 | 4 | 4 | 0 |
| Total | 9 | 9 | 0 |

Remediation began from `44ad760d` with `docs/audits/ponytail-audit.md` as the source checklist. Each fix was revalidated against the checkout. Builds and tests were limited to the changed archive, MCP, WPF fixture, probe, and installer paths.

### Finding checklist and commits

| Project | Priority | ID | Status and commit | Resolution |
|---|---|---|---|---|
| MonCore | P2 | PTA-001 | Fixed · `00334cb8` | Stream trend and rolling archives through the existing byte limits into the JSON reader. |
| MonCore | P2 | PTA-002 | Fixed · `00334cb8` | Accumulate rolling usage by case-insensitive app key in one pass. Verify first-key casing, latest display metadata, totals, and coverage. |
| WinMon.Mcp | P2 | PTA-003 | Fixed · `720538c7` | Use `HeadlessRuntime` directly in the tools. Keep Windows composition and hosted lifecycle in `SamplingOwner`. |
| WinMon.AppExitHost | P2 | PTA-005 | Fixed · `4cf61108` | Construct the isolated window and invoke diagnostic runners through typed internal access. |
| WinMon.Tests | P2 | PTA-006 | Fixed · `c921725a` | Replace private reflection in the tool-window and network-initialization fixtures with typed calls and cohesive setup. |
| WinMon | P3 | PTA-004 | Fixed · `24f4d562` | Share the ACL-protected staging and exclusive file creation for network, collection, and sensor setup assets. |
| CpuTemperatureProbe | P3 | PTA-007 | Fixed · `5f775905` | Reuse one current-process instance throughout sampling and retain process state refresh. |
| WinMon.NetworkProbe | P3 | PTA-008 | Fixed · `553a29d8` | Start the asynchronous TCP receive directly and await it after sending. |
| WinMon desktop installer | P3 | PTA-009 | Fixed · `336e804e` | Share one three-component version comparison across the desktop, CLI, and MCP installers and copy the include into staged test builds. |

### Project summary

| Project | Original | Fixed | Already Resolved | Not Justified | Blocked |
|---|---:|---:|---:|---:|---:|
| Consumer | 0 | 0 | 0 | 0 | 0 |
| MonCore.Headless | 0 | 0 | 0 | 0 | 0 |
| MonCore.Mcp | 0 | 0 | 0 | 0 | 0 |
| MonCore.Terminal | 0 | 0 | 0 | 0 | 0 |
| MonCore.Windows | 0 | 0 | 0 | 0 | 0 |
| MonCore | 2 | 2 | 0 | 0 | 0 |
| WinMon.Cli | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionService | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon.Mcp | 1 | 1 | 0 | 0 | 0 |
| WinMon.NetworkService | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorService | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon | 1 | 1 | 0 | 0 | 0 |
| MonCore.Headless.Tests | 0 | 0 | 0 | 0 | 0 |
| MonCore.Tests | 0 | 0 | 0 | 0 | 0 |
| MonCore.Windows.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.AppExitHost | 1 | 1 | 0 | 0 | 0 |
| WinMon.Cli.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.Mcp.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkProbe.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkService.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorService.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.Tests | 1 | 1 | 0 | 0 | 0 |
| CpuTemperatureProbe | 1 | 1 | 0 | 0 | 0 |
| WinMon.NetworkProbe | 1 | 1 | 0 | 0 | 0 |
| WinMon.Performance | 0 | 0 | 0 | 0 | 0 |
| WinMon desktop installer | 1 | 1 | 0 | 0 | 0 |
| WinMon CLI installer | 0 | 0 | 0 | 0 | 0 |
| WinMon MCP installer | 0 | 0 | 0 | 0 | 0 |
| WinMon MSIX | 0 | 0 | 0 | 0 | 0 |
| **Total** | **9** | **9** | **0** | **0** | **0** |

### Focused builds and tests

| Scope | Build or test selection | Result |
|---|---|---|
| MonCore | Release build through `MonCore.Tests`. Filtered `RollingUsageArchiveTests`, `ResourceTrendArchiveTests`, and `ResourceTrendCheckpointTests`. | 79 passed. Included the mixed-case app key regression and existing archive-limit and compatibility tests. An initial sandboxed restore could not reach NuGet advisory data. The retry with network access completed. |
| WinMon.Mcp | Built `WinMon.Mcp.Tests` and its server dependency. Filtered sampling ownership, diagnostics, response budgeting, stdio, and performance sampling. Then filtered connection, process, service, traffic, performance history, and archive query fixtures. | 165 and 308 passed, including real stdio startup and shutdown. |
| WinMon, WinMon.AppExitHost, WinMon.Tests | Built WinMon and the affected WPF test projects. Filtered setup brokers and batch setup, collection installer and request handling, child diagnostics, tool-window state, and network initialization. | 87 passed. A final run restricted to the edited child-host, tool-window, and network-initialization fixtures passed 25. Earlier builds stopped before test discovery while the child-host migration was incomplete. The final builds completed with zero warnings and errors. |
| CpuTemperatureProbe | Release build and `--samples 0` / `--samples 1` smoke. | Build passed. Invalid arguments produced the expected usage error. One sample produced valid JSON but had no sensor reading and returned the expected exit code 4. |
| WinMon.NetworkProbe | Release build through `WinMon.NetworkProbe.Tests` and loopback `tcp4-short` worker smoke. | 72 passed. The worker sent and received exactly 131,072 payload bytes and exited successfully. |
| WinMon installers | Inno Setup 6.7.3 compiled all three actual scripts with disposable payloads and their required defines. A standalone Pascal Script fixture exercised version comparison. | All three compiled. Seven comparison cases passed, covering upgrade, repair, three downgrade levels, invalid input, and the ignored fourth component. |
| Staged desktop installer harnesses | `Test-InstallerServices.ps1` and `Test-ServiceUninstall.ps1`. | Eight option combinations compiled, 19 orchestration cases passed, and the isolated uninstall fixture passed. |

The probe builds used `NuGetAudit=false` because advisory-feed access failed in the environment. The first attempt at the installer validation command omitted mandatory defines. The corrected command compiled all three targets. No full repository test suite was run.

### Maintainability and performance

- MonCore removes both full decoded staging buffers while preserving the decoded-byte limits, cancellation, and validation. The rolling query now keeps aggregate state per distinct app.
- A populated .NET Release probe compared the initial and final MonCore builds. Rolling query allocations fell from **17,162,320 B to 179,336 B** and median time from **58.925 ms to 21.069 ms** on 737,280 stored app-minute totals. Rolling archive load allocations fell from **522,396,376 B to 254,701,248 B**. Trend load allocations fell from **5,901,464 B to 3,936,144 B** on 1,440 populated buckets. The recorded numbers use verified populated fixtures. [Measurement details](../PERFORMANCE-HISTORY.md)
- The MCP host has 12 fewer forwarding members. The three migrated WPF fixture files call typed APIs, giving the compiler responsibility for signature checks that were previously deferred to runtime. The packaging and setup changes each give duplicate code one owner.
- The CPU probe creates at most one current-process wrapper per invocation. The TCP probe avoids one explicit thread-pool dispatch per transfer. Probe timing effects were not quantified.

### Outstanding findings and remaining risks

There are zero outstanding findings and no blocked remediations. Signed clean-machine install and repair, physical sensor readings, and elevated ETW capture remain outside the focused verification. Disposable installer and broker fixtures covered compilation and the affected orchestration. The Windows temperature host exercised the unavailable-reading path. The original audit file remains as the pre-existing untracked input. The concurrent diagnostic commit `22e11aac` was preserved separately.
