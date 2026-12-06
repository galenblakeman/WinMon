# Portable MonCore reconciliation (December 6, 2026)

MacMon previously built MonCore from WinMon 5.8.3 plus `portable-network-identity.patch`. This change ports the remaining behavior into the current .NET 10 MonCore and publishes package `6.0.2-macos.1`. Optional metadata keeps Windows defaults and positional constructors. The current Windows network service omits default-valued portable metadata from its JSON wire format, preserving the 2 MiB bound.

## Patch inventory

| Patch files | Status in current WinMon | Resolution |
| --- | --- | --- |
| `MonitorSession.cs` source-owned traffic path, endpoint lifetime collection; `MonitorSessionTests.cs` source-owned regression | Already present | Kept current recovery and owner-cache reset behavior; the older test was superseded by the stronger current test. |
| `NetworkConnection.cs` endpoint lifetime domain | Already present | Added the missing computed identity and portable frame coverage fields. |
| `ProcessNetworkSession.cs` final newline hunk; `ResourceSample.cs` scalar temperatures | Superseded or already present | Kept current file layout; added physical disk reading metadata. |
| `CaptureRules.cs`, `ConnectionHistory.cs`, `ConnectionTrafficTotals.cs`, `CsvExport.cs` | Still needed | Ported policy-aware targets, source lifetime matching, thin process retention and portable coverage CSV. Restored the existing allocation-free Windows name path and treated Unix absolute paths independently of the host OS. |
| `IncidentRecording.cs`, `IncidentTimeline.cs`, `InvestigationHistory.cs`, `InvestigationHistory.Archive.cs` | Still needed | Ported exec-segment identity, source-owned traffic correlation and bounded compact archive format 2 with format 1 loading. |
| `NetworkConnection.cs` frame coverage, `ProcessNetworkSnapshot.cs`, `ProcessNetworkSession.cs` identity and attribution, `MonitorSession.cs` optional connection retention | Still needed | Ported optional native metadata and full lifetime identities. Default Windows wire JSON remains compact. |
| `ResourceSample.cs`, `ResourceTrendArchive.cs`, `ThermalHistory.cs`, `UsageArchive.cs` | Still needed | Ported sensor generation and physical disk identity, exact-path archive policy and boot-epoch cache isolation. |
| `ConnectionCsvCharacterizationTests.cs`, `RestartHistoryTests.cs`, and seven `Portable*`/sensor test files | Still needed | Ported the characterization updates and portable regressions; added a Windows wire-shape regression. |

The patch was applied hunk by hunk. Rejected hunks were compared with current behavior; a clean patch application was not treated as proof of compatibility. The affected project builds without warnings. Focused MonCore tests pass (1,489 unit tests), and the full desktop and Store builds pass. In the unrestricted desktop run, MonCore (1,620), MonCore.Windows (1,045), network service (399), CLI (1,583) and other completed project tests passed. Both full runs stalled in `WinMon.Tests` and were stopped, so neither complete `Verify.ps1` result is a pass. The Store run reached and passed MonCore and MonCore.Windows tests before the stall; focused Store network service unit tests passed (311). The 850-process scoped-capture hot path measured 10.60 versus 10.49 microseconds per observation, with 7,008 bytes allocated in both builds; see [performance history](../PERFORMANCE-HISTORY.md#portable-capture-target-reconciliation-december-6-2026).

## Landed and departure from design

The portable metadata and archive behavior landed in `src/MonCore/Monitoring` with tests in `tests/MonCore.Tests`. Windows capture matching retains its span-based filename checks, and Windows wire serialization omits default portable fields. MacMon's Release solution build and locked restore pass on Windows; its Darwin collector and native test suite need macOS. Its legacy patch/bootstrap remain until those tests pass against the new package on macOS.
