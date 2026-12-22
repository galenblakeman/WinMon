# Startup apps

## Purpose

The Startup activity tab helps a user find commands registered for sign-in and inspect observed resource use. Registration does not establish whether Windows launched an item, how much CPU or disk it used, or how many seconds it added to boot. It shows Windows startup approval status where the known record format can be read, with Unknown for unfamiliar values; this does not prove an item launched.

## Layout and behavior

The activity panel adds a fifth tab labelled Startup. Its shared search filters registered name, executable description, publisher and command. Startup hides the shared Top selector and shows every matching entry in alphabetical order. The view has a subheader with Refresh on the left and counts of matching entries by enabled, disabled and unknown state on the right. Four columns show application, status, observed load and source. Properties, Copy details and Change in Windows live in the action bar and row menu. Command and location details remain available in Properties and Copy details. Change in Windows opens `ms-settings:startupapps`; WinMon refreshes on return, queueing one follow-up read when another inventory read is still running. The list accessibility help text retains observation and inventory coverage explanations. Executable descriptions and publisher company names come from file metadata when a direct executable or shortcut target resolves; unavailable metadata falls back to the registered name. Publisher metadata is not a verified signer identity. It remains usable in the minimum-width window and via keyboard. The tab preference persists as index 4.

On selection or refresh, a background worker enumerates HKCU and HKLM `Run` values plus the current-user and common Startup folders. Each source is read independently. Startup folders skip desktop.ini, which is folder metadata rather than a startup command. Diagnostics skip native inventory reads. No polling or sampling work is added to the normal dashboard tick.
If any readable source fails, the count bar visibly marks the inventory partial and the list accessibility help text explains the coverage. The 32-bit machine Run path is included. For Run and Startup folder entries, the view reads Explorer's `StartupApproved` record in the corresponding user or machine hive. A missing approval record means the registered item is enabled by default. It recognizes `0x02` as Enabled and `0x03` as Disabled, and shows Unknown for other or malformed values or access failures. This record format is undocumented and may change; WinMon does not write it. Windows Settings performs changes. Microsoft documents the Startup settings URI and Windows' enable/disable controls, but not the binary record format.

## Coverage and next measurement step

The follow-on observation freezes Usage totals two minutes after WinMon opens, whether the Startup tab has been visited or not. It matches only a registration command that resolves to the exact observed executable path. CPU time and process I/O are displayed for matched rows; I/O includes file, network and device counters. Unmatched rows show missing data. The window is explicitly partial: WinMon may have opened after sign-in, its initial counter baseline may miss activity, and Usage counters can be unavailable. A resource total is not a causal boot delay.

[More startup sources](STARTUP-SOURCES.md) later added RunOnce entries, packaged startup tasks and scheduled tasks. It retains disabled Run and Startup folder entries when their registrations remain present. Boot trace analysis or controlled before-and-after boots would be required for an attributable delay estimate.

## Verification and landed result

The implementation lives in `StartupInventory`, `StartupLoadCapture`, `StartupAppsView` and `MainWindow.StartupApps`. The bounded capture and exact-path matcher have focused tests. Activity tab preference and diagnostic smoke coverage include index 4, with full-width Dark and minimum-width Light captures of a seeded entry and observed load. The view does not change startup registrations or approval records.

The later action-bar update added file-metadata names and publishers and matching row menu actions. The subsequent layout update removed the Startup Top limit and hid the shared selector on this tab.

Startup rows now use the activity lists' selection border, accent, keyboard focus treatment, minimum row height and text sizes. This replaces the default WPF ListBox hover and selection appearance.

The later compact-layout update removed the summary and command/location strips. Refresh later moved to the subheader, with matching status counts opposite it; the row menu keeps only item actions. Startup no longer reads the Windows boot event.

The review fixes queue a follow-up inventory read after returning from Windows Settings, label partial counts visibly, update the tab help text, test shortcut metadata on the worker path, and remove unused boot-summary strings. Refresh remains only in the subheader; the row menu contains item actions.

The later Status filter adds All, Enabled, Disabled and Unknown at the start of the subheader, before Refresh. It combines with shared search and updates the visible-entry counts without rereading startup locations. Filtering clears a selection when its row disappears, avoiding an unintended action on another row. The choice persists through `MonitorPreferences`; an invalid saved choice falls back to All. The filter uses the existing localized status labels, and the partial-inventory marker remains visible when filtering.

Executable path resolution is separate from reading version metadata. Focused tests cover quoted and unquoted commands, commands without an executable, and the keyboard row menu. Menu actions keep the row selected when the menu opened, even if selection changes before an action runs.
