# Shared CLI and MCP libraries

Status: WinMon extraction in progress. This note reconciles the December 5, 2026 MacMon proposal with the current WinMon checkout. It is the implementation record for this milestone; the MacMon checkout is outside this work.

## Contract and boundaries

The target remains three portable `net10.0` packages: `MonCore.Headless` owns process-local sampling and transport-neutral queries, `MonCore.Terminal` owns reusable command and terminal behavior, and `MonCore.Mcp` owns MCP declarations and response policy. `MonCore` remains a portable leaf. WinMon.Cli and WinMon.Mcp compose Windows collectors, traffic, hardware, archives, update and installer behavior. Mac providers and hosts are a later task. No GUI IPC or daemon is introduced.

The current repository differs from the proposal's inspected revision: `MonCore` already has explicit `ProcessIdentityPolicy.ExactPaths`, `ProcessLifetimeDomain`, `CollectorCapabilities`, and identity-aware usage/ranking. MCP has additional archive, incident, diagnosis, history, health and capture tools. CLI has recording, settings, traffic and native setup commands. The extraction must preserve these current contracts as well as those listed in the original design.

The shared runtime accepts an `IFrameSource` factory and a required `ProcessIdentityPolicy`. Its optional `IHeadlessTraffic` contract carries a source-provided snapshot and status. It leaves the 1 Hz sampling engine in `MonitorSession`, and preserves two-publication warm-up, a two-second freshness boundary, five-second current wait, a 120-publication buffer, and a 30-second idle deadline. Leases hold collection for each request; cancellation of one waiter does not cancel another. `SamplingOwner` now composes the Windows collector and traffic client around this runtime, preserving the MCP host registration and internal test seam.

`HeadlessQueries.ListProcesses` centralizes the process ranking/filtering used by CLI snapshot and MCP process listing. It requires the identity policy and returns observation metadata, selected processes and truncation. Windows passes `ProcessIdentityPolicy.Windows`; a future Mac composition can pass `ExactPaths`. Terminal rows and safe text fitting have moved to `MonCore.Terminal`; the Windows tab enum remains in the CLI. The MCP complete-result 256 KiB budget, including duplicate text and structured content, has moved to `MonCore.Mcp`; WinMon retains its DTO-specific truncation and disclosure rules.

`NetworkConnection.LifetimeDomain` defaults to `WindowsFileTime` to preserve existing Windows source and serialized data. Connection ownership and MCP projection now join on PID, start token and domain. Opaque tokens remain strings in MCP. The portable connection model is ready to carry Unix-domain observations without guessing token units. `CapturedFrame.ObservedNetwork` now carries already-accounted source traffic directly through `MonitorSession`, preserving its rates and owner metadata without applying Windows `ProcessNetworkSession`; current Windows hosts still use their service path.

## Decisions and departures

- The Windows traffic adapter remains in WinMon.Mcp for this slice. A common platform-provider assembly is deferred until CLI sampling and watch can consume the same runtime without changing callback ordering or traffic activation timing.
- `MonCore.Terminal` currently contains row/table primitives and safe terminal text; command construction, live rendering, input and restoration still live in WinMon.Cli. This is an incomplete terminal extraction.
- `MonCore.Mcp` currently contains the response-budget engine; tool declarations and most queries remain in WinMon.Mcp. This is an incomplete MCP extraction.
- CLI snapshot and MCP process listing share one process query, but other proposed use cases are not yet centralized.
- Existing CLI and MCP links to desktop resources and product integrations remain in the Windows hosts. They must be replaced with an explicit branding/localization boundary before those frontends can be packaged as portable libraries.
- WinMon product metadata is 6.0.1. The packages use `MonCore` `3.4.1-macos.4` and shared `0.1.0-preview.3` versions to identify the current preview contents. These are local handoff artifacts, not a claim of Mac host readiness.

## Remaining WinMon milestone work

1. Move CLI bounded reports and interactive watch to shared runtime ownership without changing serialized drains, traffic activation, terminal cancellation or recording behavior.
2. Extract typed current/observation/history queries and provider contracts for hardware, saved evidence and platform activity. Keep Windows services separate from future Mac jobs. Make MCP handlers thin protocol projections with their existing privacy and status behavior.
3. Extract reusable parser construction, live rendering, navigation and input into `MonCore.Terminal`, with Windows-specific command registration and strings supplied by the host.
4. Remove all desktop-source compilation links from reusable libraries, add comprehensive portable lifecycle/query/transport tests, and run the portable suite on macOS when available.
5. Complete full Windows verification, CLI/MCP protocol/package/installer smokes, and paired collection, allocation, throughput, idle and retained-memory measurements. Investigate regressions before declaring the milestone complete.

## Package and API handoff (current preview)

Local packages are under `artifacts/shared-cli-mcp/0.1.0-preview.3/`:

| Package | Version | Direct dependencies | Current public entry points |
| --- | --- | --- | --- |
| MonCore | 3.4.1-macos.4 | none | Portable monitoring models and algorithms; `NetworkConnection.LifetimeDomain`, `CapturedFrame.ObservedNetwork` |
| MonCore.Headless | 0.1.0-preview.3 | MonCore 3.4.1-macos.4 | `HeadlessRuntime`, `IHeadlessTraffic`, `HeadlessQueries.ListProcesses` |
| MonCore.Terminal | 0.1.0-preview.3 | MonCore.Headless 0.1.0-preview.3; Spectre.Console 0.57.2 | `TerminalRow`, `TerminalTable`, `TerminalText` |
| MonCore.Mcp | 0.1.0-preview.3 | MonCore.Headless 0.1.0-preview.3; ModelContextProtocol 2.4.0 | `McpResponseBudget.Fit` |

The current source-level API for a consumer is:

```csharp
var runtime = new HeadlessRuntime(createSource, ProcessIdentityPolicy.ExactPaths,
    createTraffic: optionalTrafficFactory);
await using var lease = await runtime.AcquireAsync(cancellationToken);
await runtime.CurrentAsync(cancellationToken); // wait for a warm current publication
PublishedFrame[] window = runtime.ReadAfter(lastSequence);
ProcessQueryResult processes = HeadlessQueries.ListProcesses(
    window.Select(publication => publication.Frame.Sample).ToArray(),
    sort, filter, limit, ProcessIdentityPolicy.ExactPaths);
await runtime.DisposeAsync();
```

The `createSource` delegate returns a new `IFrameSource` for each collector restart. `createTraffic` is optional and returns an `IHeadlessTraffic`; its `Sample` supplies a session ID, snapshot and platform-defined status string. `HeadlessQueries.ListProcesses` returns selected `ProcessUsage` rows, observation time, interval, gap, unavailable count and truncation. `TerminalTable` and `TerminalText` are rendering primitives. `McpResponseBudget.Fit<T>` accepts a response, typed trimming and error delegates, and JSON options. These APIs are preview and do not yet provide the full use-case or frontend boundary needed for Mac hosts.

SHA-256 package hashes, in table order: `3E09496B388B91C4FA60D1F8AA53AAB7D3B2965B5534630E22C1C0DB859F8E37`, `2471A23782F4A0DEF5E79F0EA72F770C12BEC7919143C10B8B89F485825FBD42`, `F526996A5BEFAC198EEA927A27D79B53E85271173EAB56AB1DB71D744BF159EC`, and `7118751F278EB6551C369127A8A8F6DC83928B4B90972047831376B70AEA2E50`.

The test consumer and its generated `packages.lock.json` are in `artifacts/shared-cli-mcp/consumer/`. Restore with `--locked-mode` against a feed containing these package versions and the pinned transitive packages. A later Mac task must update its own lock deliberately and validate on macOS; no Mac checkout was modified here.

## Verification record

- Before extraction: `./tools/Verify.ps1 -TestProject WinMon.Mcp.Tests -TestScope Unit` passed 1,230 tests.
- After runtime extraction: the same MCP unit selection passed 1,230 tests. After the budget extraction, a focused null-response contract test caught a changed exception; the shared helper was corrected and that test passed.
- After terminal primitive extraction: WinMon.Cli.Tests unit selection passed 1,460 tests.
- Portable Headless tests passed eight tests on Windows, including policy requirement, serialized collection, cancellation, idle restart, bounded retention, exact-path grouping, terminal sanitization, MCP result budget and assembly boundaries. Windows-domain/Unix-domain connection, MCP projection and source-owned traffic fixtures passed separately.
- Four local packages were packed at the versions above, and a `net10.0` consumer restored in locked mode from the local feed and ran. NuGet advisory feeds were unavailable during local restore; package auditing was disabled for these local runs. No macOS execution has occurred.
- After the WinMon 6.0.1 product version bump, unrestricted `./tools/Verify.ps1` passed the solution and benchmark builds and all 14 verification steps: 12,888 tests executed, zero failures. The shared package version changes were made after this desktop build; they change package metadata, not source behavior. The restricted run failed native Windows tests because the sandbox denied event-log, pipe, registry and hotkey access.
- Published CLI `snapshot --format json` returned schema 1, ten processes and a non-gap observation; `hardware --format json` returned schema 1 and status `ok`. MCP stdio passed initialization, discovery, snapshot, diagnosis and shutdown. MCP package validation passed from a source-free path with spaces and a missing child `DOTNET_ROOT`; its SDK integration test executed once and passed after the stale filter in `Test-McpPackage.ps1` was corrected.
- The whole-server MCP performance test passed for unchanged `HEAD` and the current published host. Its 40 paced snapshot calls had 1.770 ms and 1.807 ms median latency, mean one-second allocation rates were 329 and 333 KB/s, and retained GC heap was 9.32 and 9.03 MB, respectively. A focused synthetic CLI snapshot projection measured 0.329 and 0.285 ms median time and 270,993 and 271,305 bytes per report. See [performance history](../PERFORMANCE-HISTORY.md). These single pairs show no clear regression but do not cover CLI watch or desktop UI.
- After the shared package version bump, unrestricted `./tools/Verify.ps1 -Store` passed the Store-variant solution and benchmark builds and all 14 verification steps: 12,710 tests executed, zero failures. Installer smoke requires an installer and clean Windows VM, which were unavailable here. Do not treat these passes as completion of the WinMon milestone.

## Original design relationship

This note implements the WinMon-first sequence and acceptance criteria from `../MacMon/SHARED-CLI-MCP-DESIGN.md`. The original proposal's macOS measurement semantics, archive ownership, launchd scope and native packaging constraints remain requirements for the later Mac task. Where this note describes an incomplete extraction, the original acceptance criteria still apply.
