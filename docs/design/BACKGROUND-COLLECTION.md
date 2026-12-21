# Background collection

Status: implemented in the background collection worktree on .NET 10. Installed service validation remains open.

## User experience

Add **Background collection** as a top level Settings page beside **Hardware sensors** and **Process traffic**. Give it the same sidebar status indicator. Put the **Collect resource trends when WinMon is closed** checkbox on this page and default it to off. The first enable requires administrator approval and starts a Windows service configured to start at boot. Closing WinMon or signing out leaves it running. Collection resumes after sleep or a reboot, with gaps for time when readings were unavailable.

Apply changes on **Save**, matching the existing optional service controls. The sidebar shows **On** when collecting or warming up after a successful start, **Off** when disabled, and **Unavailable** when the build does not support the service or collection is enabled but cannot operate. Pending checkbox edits leave the indicator on its current state. The page shows the detailed state, last successful reading, and any checkpoint error. A checkpoint error can accompany **On** while fresh readings are still arriving. If elevation is canceled or the operation fails, keep the page open and show the observed state and any available repair action.

In **History → Longer trends**, add a source selector with **This computer** and **WinMon session history**. Default to **This computer** while background collection is enabled. The machine timeline includes readings from when WinMon is open, closed, and signed out. On disable, default back to the existing desktop archive and keep the machine archive selectable until cleared or expired. Show the configured scope, latest reading, and observed coverage. The recent detailed view continues to use the desktop's detailed samples, so **Open detailed history** is available only where a matching desktop observation exists for that metric and device.

Put **Clear background history** and any **Repair** action on **Background collection**. The existing desktop archive clear action remains on **Settings → History**. Confirm the machine clear, which affects every account granted access to that archive. Disabling first prevents automatic restarts, then stops the service and retains history within the seven day window. Clear while enabled starts a fresh recording. Use the existing optional service page layout and localize labels, help text, and accessibility names in all supported cultures.

## First release scope

Record machine CPU and memory, the system volume, an automatically selected network adapter, and GPU utilization where available under the service account. Show actual recorded device labels. Use machine defaults so collection can start before sign-in and a second user cannot change targets by opening WinMon. Store one minute aggregates for seven elapsed days, using the same interval weighting, coverage, device breaks and gap semantics as Longer trends.

Process names, app Usage totals, Connections, detailed history and automatic incidents stay with the desktop session in this release. Temperatures, fans and hourly per-app traffic were added later; see [Background sensors and per-app traffic](BACKGROUND-SENSORS-TRAFFIC.md). Keep both existing desktop history options independent of the machine collection setting.

## Collection and persistence

1. Add a small `WinMon.CollectionService` Windows host using `ServiceBase`, following the lifecycle pattern in `WinMon.SensorService` and the repository's `System.ServiceProcess.ServiceController` 10.0.15 reference. Use a Windows resource sampling path that reuses the existing counter code without the full process inventory, service tree or endpoint enumeration of `WindowsFrameSource`. Keep sampling and persistence independent of WPF. Use a single sampling loop and start with a proposed two second cadence, within the current archive's five second maximum accepted interval.
2. Reuse the portable `ResourceTrendArchive` for validated, weighted buckets and atomic checkpoints. Store machine data in an installer protected WinMon directory under `%ProgramData%`. The service is the sole normal writer. Keep the existing desktop file in its current location. Each source owns its timeline, so overlapping observations are never blended. The desktop loads the latest committed machine snapshot asynchronously when opening or refreshing Longer trends. Display the snapshot time so users can see checkpoint lag.
3. Checkpoint dirty data about once a minute off the sampling loop, with a final bounded flush on an orderly stop. Use a fresh baseline after restart, sleep, counter reset or a long sampling delay. A hard termination can lose the uncommitted interval. Preserve the last good snapshot on disk errors. Keep collection and checkpoint health distinct, and expire old data when querying a stopped archive. Preserve rejected files until explicit clear or repair.
4. Serialize clear with checkpoint writes. Clear completes only when the previous generation can no longer be published. When the service is stopped, use the elevated management action under the same exclusive writer lock. A desktop read already in progress must discard its old result after a successful clear.

## Installation and access

Ship with the signed desktop installer as an optional component. Reuse the signed service bundle and elevated setup pattern. Install binaries and dependencies in an administrator writable directory under `%ProgramFiles%\WinMon`. Use the dedicated virtual account `NT SERVICE\WinMonCollection` and grant that account write access to the archive before its first launch. An administrator policy grants read access to the requesting account and any explicitly provisioned accounts. Resolve the requesting SID through the existing setup broker pattern so entering another account's credentials at UAC grants access to the correct user. Ordinary reads use protected files with permissions inherited by replacement snapshots. The collector itself can run without an IPC server. Service status comes from SCM and a small service written health record. Service control and archive deletion use the elevated management action.

Keep the service and data format compatible across desktop updates. The elevated setup helper owns stop, replacement, restart when enabled, and rollback if the replacement fails. Preserve the prior enabled state and archive across upgrade. Register a separate Installed apps entry for machine service removal because the desktop installer is per user. Removing the machine component stops and unregisters it and offers to delete or retain the machine history. Use bounded SCM recovery for unexpected exits and surface persistent failures. A canceled or partial install should leave an identifiable state that can be repaired from Settings.

Start with the installed desktop build. Portable and Microsoft Store builds show a short availability explanation. The current MSIX manifest declares an app startup task. Packaged services need a separate restricted capability that Microsoft says is unlikely to be approved for Store submissions. [Microsoft capability guidance](https://learn.microsoft.com/windows/apps/package-and-deploy/app-capability-declarations#restricted-capabilities)

The service is headless and can run without a signed-in user. Counter availability under the dedicated virtual account is an implementation gate. Show unsupported metrics as unavailable and keep the remaining metrics recording. The virtual account provides a dedicated identity at initial service creation. Windows documents that adding a service SID to a shared account can require a reboot to take effect. [ServiceBase on .NET 10](https://learn.microsoft.com/en-us/dotnet/api/system.serviceprocess.servicebase?view=net-10.0) · [CreateService](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/nf-winsvc-createservicew) · [Service SID configuration](https://learn.microsoft.com/en-us/windows/win32/api/winsvc/ns-winsvc-service_sid_info)

## Implementation and acceptance

1. Prove CPU, memory, disk, network and GPU coverage with the actual service account on supported Windows versions before finalizing the metric list. Validate the existing five second gap rules at the proposed cadence. Measure sampler CPU, working set, disk writes and the cost of running alongside the desktop. Record the before and after results in the performance history.
2. Implement the headless writer and protected installer lifecycle. Exercise close and reopen, sign-out, boot before sign-in, sleep and resume, crash recovery, stale status, device changes, full disk, interrupted checkpoint, clear during a checkpoint, upgrade rollback, uninstall and unauthorized access from another local account.
3. Wire the Background collection Settings page and the Longer trends source selector. Verify sidebar status through pending edits, canceled elevation, successful enable and disable, and an unexpected service stop. On an installed build, enable collection, close WinMon for ten minutes, reopen it and verify that the chart shows observed minutes through the closed period. Verify inaccessible and stale snapshots, retained data after disable, source selection and keyboard access. Run full desktop and Store verification, then inspect the Settings and History smoke PNGs.

## What landed

The worktree implements the Settings page, archive source, service, and signed setup. Removal from Settings offers to clear or keep history. Removal from Windows Installed apps retains history. Signed desktop setup is available on demand in Settings. WinMon checks for a newer service bundle after an in-app update. Counter availability before sign-in, installed service lifecycle, and continuous collection performance still need measurement on a signed installation.

The desktop build, focused desktop and Store tests, NativeAOT setup build and release signing fixture passed. Capture smoke passed 95 renders, including the Settings page and a synthetic machine trend in the minimum size History window. The full desktop test host stalled after 3,492 passing tests. The test runner reported a Connections toolbar characterization case as active when the host was stopped. The [performance record](../PERFORMANCE-HISTORY.md) covers sampling and checkpoint measurements under the interactive account.

### Settings and recorder follow-up

Settings polls the installed service separately from the status decisions and UI updates. The tests cover stale and missing readings, failed checkpoints, repair availability, and preserving a pending checkbox edit. The service gives the recorder samples, a monotonic clock, and checkpoint and health writers. Tests cover gaps, suspension, checkpoint cadence, failure recovery, and the final flush after a pending write.

With measured Cobertura line coverage and compiled complexity, `ReadBackgroundCollectionAsync` dropped from CRAP 4,692 to 72 and `CollectAsync` from 1,190 to 20. The tested Settings projection and recorder entry point each scored 10 at 100% line coverage. The separate native Settings probe scored 110 and remains unexercised by the unsigned fixtures. One full module from the final focused service run supplies the service observations in the follow-up score CSV under `artifacts/crap-background-after/`.

### Setup and ACL follow-up

Collection data validation separates owner checks from allowed write permissions. Tests use in-memory descriptors to cover trusted owners, a service owned file, untrusted direct and inherited writes, and read and deny rules. Setup entry keeps request validation, lease acquisition and failure handling at the entry point. The operation dispatch runs under the acquired lease. Controlled host tests cover authorization, cancellation, commit and rollback without managing a Windows service.

`CollectionData.ValidateSecurity` dropped from CRAP 420 to 8 and `SetupService.BeginAsync` from 342 to 4, both at 100% measured line coverage. The new owned-operation and maintenance-routing helpers scored 2.01 and 6.29. The final score CSV under `artifacts/crap-collection-setup/` uses fresh coverage for the complete CollectionSetup module and carries forward the other worktree reports. Live installation and ACL verification on an installed system remain open.

### Focused CRAP remediation

The collection service holds its writer lock through the final archive flush. The disk-backed fixture verifies exclusive ownership, stale health removal, and the final checkpoint. The native sampler test delivers suspend and resume notifications to the service adapter and checks that sampling resumes with a fresh baseline. Settings tests verify status refresh, disabled operations, and preservation of pending checkbox edits. Setup tests cover readiness, request validation, acknowledgment, rollback, and restoration after a history clearing failure.

| Method or responsibility | CRAP before | CRAP after |
| --- | ---: | ---: |
| Settings refresh entry point | 4,692 | 2 |
| Settings status refresh and projection | — | 8 and 10 |
| Settings collection command | 272 | 2 |
| Service collection entry point | 1,190 | 2 |
| Disk-backed archive session | — | 4 |
| Service power-aware sample reader | 20 | 4 |
| Collection data security validation | 420 | 8 |
| Setup entry point | 342 | 4 |
| Service install transaction | 110 | 10.20 |
| Removal preparation and commit | 20 each | 4 each |
| Machine trend archive refresh | 72 | 6 |
| GPU and resource sampler entry points | 34 and 31.40 | 26 and 24.79 |

The score CSV and coverage manifest in `artifacts/crap-goal/batch-09/` cover 217 changed methods. They use compiled complexity and measured Cobertura line coverage from focused tests and instrumented History smoke. The archived unchanged build under `artifacts/crap-goal/inherited-baseline/` measured the same compiled complexity for the Settings dialog, startup handler, trend presentation, and diagnostic layout loop. The Settings save handler fell from complexity 34 to 32. The GPU and resource sampler entry points retain complexity 26 and 24, with complexity 22 each on the unchanged build. Machine trend rendering and the added GPU and processor helpers scored 10.29, 8, and 2, respectively.

Six methods still score 20 with zero measured lines in the focused run. They bind to native service configuration and restoration, the signed elevated pipe handshake and launch, installed-service readiness, and the real Settings status probe. Focused fixtures cover configuration parsing, protocol exchange, readiness polling, and status projection. Running the signed service under SCM, applying its ACLs and start policy, and completing the UAC setup handshake require installed-service verification.

The local signed verification attempt published the service and NativeAOT helper. Azure Artifact Signing returned HTTP 403 for the service binary, so installation and collection after WinMon exits remain unverified. The follow-up run passed 513 focused tests and reproduced the six scores in `artifacts/crap-goal/installed-service-preflight/six-service-methods.csv`. The managed coverage configuration omits the three methods in the published NativeAOT helper.

## First-install directory validation

The first signed host installation failed during `protect` with `0x80070005` after creating the correctly protected data directory. The earlier `DirectoryInfo.Exists` check cached the missing directory's metadata, and ACL-based creation left that cache unchanged. Validation then interpreted the stale attributes as a reparse point and rolled the service back. Refreshing filesystem metadata before each reparse check fixes the first-install path while retaining all owner and writer checks. A disk-backed .NET 10 regression reproduces the original rejection after ACL-based creation and verifies the refresh. All 68 focused collection setup tests and the corrected helper's NativeAOT publish passed. Signed host verification of the corrected helper remains pending; a subsequent attempt can use the already-created protected directory.

## History clearing after interruptions

`CollectionData.Clear` removes committed snapshots and known temporary trend, recent-history and health files left by interrupted writes. It validates the data directory and every entry before taking the exclusive writer lock, then deletes only recognized history filenames. Unrelated files and the lock remain. An absent data directory needs no cleanup.

Removal with clearing honors that choice even when the service registration is already missing. The helper uses the fixed Windows SID for `WinMonCollection` to validate retained data without looking up a deleted service account. Existing services still stop before clearing, and a clearing failure still restores their previous state. Missing-service failures stop removal before retiring installation files. Tests cover abandoned files, unrelated files, lock contention, rejected access, absent data and the removal acknowledgment and failure paths. This corrects the original implementation's incomplete clearing; live elevated lifecycle verification remains separate.

## Collection audit corrections

Minute archive writes now gate only subsequent archive writes, so health publication continues while a checkpoint is pending. Recent-history startup removes abandoned temporary files through the existing checkpoint-owner reader under the session's writer lock. Rejected snapshots remain at the original path and block recent checkpoint replacement until explicit clear and restart, with checkpoint failure included in health. Valid expired snapshots may be replaced. Minute trend recording remains independent. Regression tests cover a pending write and its later failure, rejected and unknown-version snapshots across restarts, clear recovery, expired history, and temporary-file cleanup with an open writer and an unrelated file.

These changes implement the intended separation of collection and checkpoint health and the rejected-file preservation rule. They add no new archive format, quarantine files, or repair operation. Installed-service validation remains outside these controlled regressions.

## Checkpoint performance

Profiling full retained histories identified transient checkpoint buffers and minute-archive compression as recurring costs. Minute archives now serialize directly through bounded decoded/compressed streams into the atomic temporary file; they no longer materialize the entire JSON and compressed output in memory. The service selects Fastest compression, while existing callers retain SmallestSize. Resource-only recent-history chunks use 4 KiB staging buffers, with the existing 64 KiB path retained for desktop process history and optional investigation chunks. Formats, limits, failure reporting, retention and checkpoint scheduling remain unchanged. The measured CPU/allocation improvement and larger minute-archive tradeoff are recorded in [performance history](../PERFORMANCE-HISTORY.md#collection-service-checkpoint-profiling-december-12-2026). This implements the existing background collection design with lower checkpoint overhead; installed service-account profiling remains separate from the interactive-account measurements.

The sustained follow-up reuses unchanged minute snapshots and their validated UTF-8 encodings. Cached values wrap privately owned dictionaries as read-only, and every mutation invalidates the minute snapshot. Only those immutable instances enter a weak encoding/validation cache; caller-created data, cloned records and mutable probe arrays retain full validation and serialization. Header/order checks and file size limits still apply on every save. Retired snapshots can be collected without a separate eviction timer. Source-generated bucket serialization batches through a bounded buffer without flushing the compressor for each bucket. This keeps formats and cadence unchanged while meeting the further 25% CPU/allocation target in two 15-minute service-account pairs. [The sustained report](../comparison/performance/collection-service-2026-12-12/sustained/README.md) records retention/coverage verification and the cache memory tradeoff. It does not establish disk/GPU counter availability on this service account or measure SCM startup.

## Repair and disabling recovery — December 14, 2026

Repair now recognizes the administrator-protected developer collector that predates installed-files.json. Recognition requires the exact developer marker, the service executable, a valid account policy, and the normal owned-service configuration checks. It does not create an inventory for unverified files. The signed replacement follows the existing staging, acknowledgment and rollback transaction, preserves recorded history, and retains the entire old installation in a quarantine sibling. Interrupted swaps accept that same legacy form. Unmarked or writable trees remain rejected.

The legacy policy can authorize disabling without first repairing: Save sets Disabled startup and stops collection, retaining history. Settings tracks a pending checkbox edit explicitly so polls and failed operations cannot recheck it. Failures show the helper's bounded original message, stage and error code, with a system-message fallback for older helpers. Every new UI label is translated. The feature smoke captures the unchecked draft after a simulated failed disable and the detailed failure dialog.

Landed in InstalledFiles, SetupService, NetworkSetupWire, NetworkSetupBroker, BackgroundCollectionController and SettingsWindow.BackgroundCollection, with controlled UI/protocol tests and isolated elevated recovery/rollback/security regressions. This extends the original design only to the recognized developer installation; it does not relax repair for arbitrary unmanifested trees or add history deletion to Repair.

Focused verification: 101 desktop background-collection/broker/resource/rendering tests, 100 corresponding Store unit tests, 76 collection setup unit tests, and 10 isolated elevated recovery tests passed on December 14, 2026. The pending-disable and detailed-error PNGs were inspected. Broad verification was stopped at the user's request to keep testing focused. No new signed release was packaged or installed during this source change.

## Disable failure while waiting for the service process — December 14, 2026

An installed virtual-account collector reproduced error 5 when its process was opened with SYNCHRONIZE and SeDebugPrivilege disabled; the same operation succeeded with that existing administrator privilege enabled. Elevated PowerShell had the privilege enabled and therefore masked this difference from the signed NativeAOT helper. The direct disable completed with the collector Disabled/Stopped and both history files retained.

NativeService now retries a denied process-open once, temporarily enabling SeDebugPrivilege from its existing token. ProcessWaitPrivilege saves and restores the exact previous privilege state using [AdjustTokenPrivileges](https://learn.microsoft.com/windows/win32/api/securitybaseapi/nf-securitybaseapi-adjusttokenprivileges). It does not request process termination or memory access. The existing fixed-service identity/configuration/security checks and real process-exit wait still precede any file replacement. If privilege assignment, opening, or restoration fails, setup stops and closes any acquired process handle. Disable failures now distinguish changing startup configuration from stopping the service instead of reporting the unknown phase.

This follow-up lands in NativeService, ProcessWaitPrivilege and the disable transaction, with focused retry/disposal and rollback regressions. It fixes the native process-access failure in addition to the earlier checkbox/error-display corrections; the installed signed helper still needs a newly signed package to receive it.

Focused verification of the follow-up passed: 12 process-access/exit tests and 32 collector transaction tests; affected network, collection and sensor helpers built without warnings. An isolated NativeAOT probe denied SYNCHRONIZE on an owned child with debug privilege disabled, then confirmed the fixed collection helper acquired the handle, restored the disabled privilege, and waited for actual child exit (exit code 0). The probe touched no installed service or history. Evidence is under artifacts/collection-disable; interactive validation of a newly signed helper remains pending.

## Enable latency — December 14, 2026

The live Save trace took 13.967 seconds to re-enable collection because the checkbox invoked a full install and the recorder published an invalid warm-up health timestamp before waiting another eight seconds to publish a valid one. Re-enable now uses an explicit enable operation. A complete owned installation is reused only when the signed package's setup-helper hash matches the installed helper and the requesting account is already authorized. Reuse starts automatic collection under the existing readiness-acknowledgment and rollback protocol. Repair remains a full replacement; changed packages, incomplete trees and new accounts still install normally.

The recorder waits for its first valid sample before starting the health cadence. Subsequent health updates keep their eight-second schedule. The Settings window shows Saving… and a starting message while enabling, preserves cancellation and errors, and prevents an old status poll from overwriting progress. The focused UI diagnostic captures this pending state.

This lands in SetupService, NetworkSetupBroker, BackgroundCollectionController, CollectionRecorder and SettingsWindow.BackgroundCollection. Focused tests cover package/account fallback, no-swap enable, acknowledgment rollback, failed-start restoration, warm-up health cadence and progress. It retains the freshness verification rather than closing Settings before setup has succeeded.

### Performance counter access

CPU and memory totals can reach the service archive even when the service logon cannot read PDH counters. Collection setup now grants the existing virtual service account read access through **Performance Monitor Users**. The same setup path repairs a missing grant and refreshes the service token before sampling. Failed setup restores the previous grant state, and uninstall removes the collector identity from the group. Ask AI uses the new disk latency and paging samples through its existing background history source.
