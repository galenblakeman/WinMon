# Startup apps and boot duration

## Purpose

The Startup apps activity tab helps a user find commands registered for sign-in and compare them with the latest Windows-reported boot duration. Registration does not establish whether Windows launched an item, how much CPU or disk it used, or how many seconds it added to boot. The interface labels the entries **Registered** and states that sign-in load was not recorded.

## Layout and behavior

The activity panel adds a fifth tab. Its shared search filters name and command; the Top selector hides because this is an inventory rather than a ranking. The view has a refresh command, boot summary, explicit inventory coverage, three columns (application, status, source) and selected-entry command and location details. It remains usable in the minimum-width window and via keyboard. The tab preference persists as index 4.

On selection or refresh, a background worker enumerates HKCU and HKLM `Run` values plus the current-user and common Startup folders. Each source is read independently. Diagnostics skip native inventory reads. The boot summary reads the newest event 100 from `Microsoft-Windows-Diagnostics-Performance/Operational`, validates its provider and positive `BootTime` millisecond field, and reports its timestamp. Missing, inaccessible and malformed records display Unavailable. No polling or sampling work is added to the normal dashboard tick.
If any readable source fails, the coverage line marks the inventory partial. The 32-bit machine Run path is included.

## Coverage and next measurement step

This first delivery does not enumerate packaged startup tasks, scheduled logon tasks, or entries that Windows has disabled. It also does not measure per-app sign-in activity. Those omissions are visible in the view rather than silently treated as zero. A later observation path should begin at sign-in, record process lifetime and CPU/disk activity with explicit coverage, and separate that resource use from causal seconds added to boot. Boot trace analysis or controlled before-and-after boots would be required for an attributable delay estimate.

## Verification and landed result

The implementation lives in `StartupInventory`, `WindowsHistoryEventReader.ReadLatestBoot`, `StartupAppsView` and `MainWindow.StartupApps`. The boot XML parser has focused tests for valid and unrelated or invalid records. Activity tab preference and diagnostic smoke coverage include index 4, with full-width Dark and minimum-width Light captures of a seeded entry. The shipped view is read-only, and it does not change startup registrations. No readable boot event was available on the development machine, so native event decoding remains unverified there.
