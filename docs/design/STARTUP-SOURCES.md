# More startup sources

Startup Apps listed Run keys and Startup folders only, so an app that starts from a scheduled task, a RunOnce entry or
its own package was missing.

## Design

- `WindowsStartupInventory`, which the tab, Ask AI and MCP already share, reads the added sources: user and machine
  RunOnce keys (with the 32-bit machine key), scheduled tasks with a sign-in or startup trigger, and startup tasks
  declared by the packaged apps registered for the current user.
- Each row's **Starts from** column names its source.
- Scheduled tasks come from the Task Scheduler COM service. A task counts as disabled when the task, or each of its
  sign-in and startup triggers, is disabled.
- Windows itself registers a few dozen such tasks under `\Microsoft\Windows`. They would bury the apps, so they have
  their own source, **Windows task**, and are listed after **Windows tasks** is selected in the tab. The control shows how
  many there are. Ask AI leaves them out unless the question names one.
- Packaged startup tasks come from each package's manifest and the state Windows stores for the user. The WinRT
  `StartupTask` class only sees the caller's own package. Bundles and resource packages have no app manifest and are
  skipped.
- RunOnce entries have no approval record and are shown as enabled.
- Every source is read on its own. When one fails, a line above the list names it, and the rest still appear.
- Without administrator rights, Task Scheduler leaves out tasks the user may not see and reports no error. The tooltip
  on **Starts from** says so.
- Everything is read-only. The added reads run on the existing worker, on open and on refresh.

## What landed

Everything above. An app name that a package stores as a resource reference falls back to the description of its
executable, then to the package name.
