# Background collection in desktop setup

Status: implemented, December 14, 2026; focused verification passed.

## Setup page

Add one optional task below Hardware sensors on the existing **Select Additional Tasks** page:

```text
☐ Create a desktop shortcut
☐ Process traffic: Monitor network traffic by process
☐ Hardware sensors: Show hardware temperatures and fan speeds
☐ Background collection: Collect resource history when WinMon is closed
```

Keep the existing task spacing, native checkbox appearance and keyboard behavior. Allow the new label to wrap at larger text sizes. Add a short note below the task list:

> Selected monitoring features require administrator approval to install.
>
> PawnIO is installed if needed for hardware sensors.
>
> Background collection installs a Windows service that starts with Windows and continues after sign-out. It records resource readings and, with the network service, hourly traffic per app, readable only by that app's account and administrators. Manage it in Settings > Background collection.

The new checkbox is unchecked by default. It is independent of network monitoring and hardware sensors; neither is required. Checking it requests installation **and enablement**, rather than merely copying service files. Keep history retention and device selection in the existing Settings/History experience.

Unchecked means **make no change**. During reinstall or upgrade, it must not disable an existing service, revoke access, remove the service or delete history. Do not use the checkbox to display installed service state. A machine service may already be enabled by another Windows account.

## Existing implementation to reuse

The repository references WinMon 6.1.0, .NET 10 (SDK 10.0.405) and Inno Setup 6.7.3. `tools/New-Release.ps1` already creates and embeds the signed collection bundle through `CollectionServiceBundleDirectory`. Before this change, `packaging/WinMon.iss` exposed network and sensor tasks only, with no collection install startup mode alongside those commands.

`BackgroundCollectionController.ApplyAsync("install", token)` already uses the collection setup broker, protected installation and verification path. Verification requires fresh collection health and an archive, beyond SCM reporting Running. Reuse that path rather than adding direct service-control commands to Inno Setup.

Background collection is machine-wide. Its protected data remains governed by the existing requesting-account authorization. Current history behavior includes recent resource-only samples and longer resource trends; see [Background collection](BACKGROUND-COLLECTION.md) and [Recent background resource history](RECENT-BACKGROUND-HISTORY.md).

## Installation flow

1. Expose a stable `collectionservice` task only when the release includes the signed collection setup bundle. Add a proposed `CollectionServiceSetup` compiler define, defaulting to disabled, and pass it from signed release packaging. Omit the task from unsigned and Store distributions.
2. Add a proposed `--install-collection-service` headless desktop startup command, following network and sensor setup. Include it in existing single-instance/update exclusion and installer exit-code handling. It must not open the dashboard or start ordinary desktop sampling.
3. After desktop files are installed, invoke the command through the existing original-user installer launcher when the task is selected, before the optional Launch WinMon action. The normal signed broker requests administrator approval. Preserve original-requester SID handling when different administrator credentials are supplied.
4. Reuse the existing install operation to provision access, enable automatic startup and start collection. A compatible existing installation should be reused; preserve its archives and other accounts' access. Use existing replacement/rollback behavior when an update is required.
5. Return success only after the existing readiness verification passes. The collection setting is derived from machine service state; do not invent a desktop preference flag or reuse the network/sensor preference switches.

Keep the existing independent optional-service operations and approval boundaries. Combining installer approvals is a separate feature and is not promised by this checkbox.

## Failure and repeat installation

The desktop installation completes even if background setup is declined or fails. Show:

> WinMon was installed, but background collection could not be enabled. You can try again in Settings > Background collection.

Log the setup result and preserve broker diagnostics. Do not report collection as enabled after a timeout or failure. A late or partial service start is reconciled by the existing observed Settings status; the installer must not blindly disable a shared service as cleanup.

Use the same opt-in task persistence policy as the existing optional service tasks, with regression checks that ordinary unattended upgrades do not newly enable collection. Explicit silent task selection may request installation and still encounter administrator approval; it does not bypass elevation. A failed optional task must be visible in the installer log.

## Implementation and acceptance

- Add localized task, explanatory note and failure-message resources to all supported resource files; regenerate typed strings and pass the installer text through release packaging.
- Extend `App.StartupMode.cs`, `App.xaml.cs` and focused startup/installer tests for dispatch, unsupported bundles, busy/update exclusion, cancellation, readiness failure and success.
- Extend `tools/Test-InstallerServices.ps1` and `tools/Test-ReleaseSigning.ps1` for collection-only and combined packaging, original-user execution, unselected no-op, failure reporting and signed/unsigned gates. Include collection-only builds in shared optional-service code guards.
- Inspect the actual compiled task page at normal and enlarged scaling, including wrapped labels, keyboard order and the explanatory note. Verify the Ready to Install summary reflects selection.
- On a signed installed build, verify declined approval, fresh installation, existing enabled/disabled service, upgrade with retained history, alternate administrator credentials and restart persistence. Close WinMon, allow collection, reopen and confirm observed resource history spans the closed interval. Fixture tests cannot establish these behaviors.
- Run full desktop Verify and Store Verify for startup changes, plus relevant Settings/History smoke modes. Update README and DEVELOPMENT after implementation. This adds no sampler changes; measure performance if implementation expands collection or startup work beyond the existing setup path.

## What landed and departures

Implemented the unchecked signed-installer task, explanatory note, localized packaging text, headless startup command, availability gate and existing broker/readiness verification. No preference flag or sampler change was needed. The optional-service fixture covers all eight packaging combinations and 19 orchestration scenarios; the signing fixture checks collection gating and text forwarding.

Installed service changes, alternate-credential elevation, restart persistence and actual collection across a closed desktop remain native acceptance work. Focused desktop and Store verification each passed 224 startup, installer, string-resource and background collection tests. Both builds completed with zero warnings/errors. `Test-InstallerServices.ps1` passed all eight compile combinations and 19 orchestration cases. `Test-ReleaseSigning.ps1` passed signed/unsigned packaging and signature gates using simulated build/signing boundaries. The compiled installer preview was inspected on the current desktop: the new task is initially unchecked, its help text fits, selection toggles, and the Ready to Install summary includes the selected task. The preview blocks installation before file changes. Enlarged text/scaling was not exercised. Full desktop and Store runs were stopped at the user’s request to keep tests focused.


### Settings terminology follow-up

All three monitoring tasks now use the Settings page name followed by a benefit. Administrator approval is explained once below the tasks. The shared note appears for any monitoring-enabled package; PawnIO and background-service details appear only when those components are offered. Task identifiers, defaults and setup behavior are unchanged. All monitoring task labels and note text come from localized resources, including the formerly hardcoded network task.

Focused follow-up verification passed 39 string-resource tests with zero failures/skips and a warning-free desktop test-project build. The installer fixture passed eight compile configurations and 19 orchestration scenarios; signing and uninstall fixtures passed. The compiled all-options preview was inspected: all three task labels fit on one line, the shared approval/PawnIO/background notes fit below the list, and all monitoring tasks remain unchecked. No service installation or runtime behavior change was exercised.

### Compact note spacing

The task page now measures the populated checkbox rows and places the notes 12 scaled pixels below the fitted list, with a small list inset. It retains the available-height limit so longer wrapped rows can scroll without overlapping the notes. The compiled preview was inspected with all three monitoring options; the notes now sit close to the checkboxes. All eight installer configurations and 19 orchestration scenarios passed. No runtime or resource changes were needed for this spacing adjustment.
