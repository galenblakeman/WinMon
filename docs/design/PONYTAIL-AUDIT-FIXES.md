# Ponytail audit fixes

Automatic capture discovery and writing use the same metric names. The desktop recognition path and MCP report reader also share the fixed report header parser.

Ask AI keeps the last provider contacted when it answers locally, so switching providers still prompts for review before a prior conversation is sent. Legacy chats whose last reply has no provider origin require review before reuse with a cloud provider. Each saved chat has its own file, and older history migrates on first use.

The 24-hour Ask AI summary uses desktop readings where available and fills missing metrics from background collection in matching UTC minutes. Daily and rolling usage archives keep the shared writer lock for the session and tolerate load or checkpoint failure independently.

The six changes landed in the desktop app and the shared capture reader. Regression tests cover provider review, chat migration and isolated saves, complementary trend readings, usage archive failures, and discovery and pruning for each affected capture metric.

## December 21, 2026 audit follow-up

- Bound streamed AI response bytes and line size before decoding JSON. Keep the existing reply limit and cancellation semantics.
- Persist a small summary before every chat transcript. Load only summaries for the history list, read a full chat on selection, and upgrade old individual files on first listing. Reject files over 8 MiB without replacing the last successful save. Preserve invalid legacy history under a separate name and let new chats save. A temporarily locked chat or legacy file is retryable and does not block other chats. Clearing history includes the preserved legacy files.
- Count each wall-clock interval at most once when building historical usage and mark a clock overlap partial. Retain the leading CPU, I/O and GPU consumers when the 512-app minute limit is exceeded.
- Reuse the same Windows process handle implementation for priority and other controls without changing the public priority interface or requested rights. Use an identity-free headless collection overload while retaining the old shared-package signature for compatibility.

The changes keep the existing file-per-conversation JSON representation readable by older builds; the summary is an additional first property. The legacy migration now deliberately preserves damaged files separately instead of failing every later save. No provider, service or settings schema changed. Each affected boundary has focused regression coverage.

## December 21, 2026 whole-repository audit

The audit found 20 issues across archives, services, network accounting, updates, Ask AI, MCP and duplicated code. All 20 are fixed.

- The minute, rolling and daily archives flush to disk before the rename that replaces the old file. When the clock is behind a just-loaded archive, the minute and rolling archives pause recording until the clock passes the saved end. They do not delete the saved minutes. The background collector moves a damaged minute archive aside as `.invalid-<id>` and starts empty instead of failing to start. Its recent-history recorder waits for the clock to pass a snapshot dated in the future, then replaces it.
- The sensor and network pipe servers keep listening when a client connects and closes before the server waits (`The pipe is being closed`). The replacement pipe instance is created before the old one is disposed, so the pipe name stays owned.
- `ProcessNetworkSession` keeps at most 1,024 absent lifetimes. Beyond that it drops the longest-absent and marks the session totals approximate. Before, the lifetimes of exited processes filled the 8,192 slots and new processes stopped being counted.
- Event 129 is filed under Storage unless it comes from the Windows Time service. MCP `system_events` reports coverage the same way Ask AI does.
- Application matching is one exact-name rule (`ProcessSearch.MatchesApplication`) shared by Ask AI and the MCP detailed history.
- A settings file that cannot be read is no longer replaced with defaults. The installed MCP PowerShell shim runs regardless of the machine's script execution policy. An update whose installer was interrupted after the five-minute window is resolved: it is marked succeeded if the new version is running, otherwise failed.
- Ask AI stops reading saved incidents once a full page is newer than the next file's write time. The daily usage archive reuses a past-range query until a sample lands in that range. The MCP minute-archive reader reuses parsed buckets while the file's write time and length are unchanged.
- Lean: removed three unused members. Process end, priority and control share one lifetime check through `IProcessLifetimeTarget`, which replaces the two empty `ITarget` interfaces. The startup list uses the `MonCore.Windows` startup enums directly. CSV export and service actions share `TestOverride<T>`. A disk test removes the empty `WinMon-DiskTest-*` folders an earlier killed run left behind. The four percent formatters are now `TableMetricText.Percent`, which also gives the flight recorder localized percent and missing-reading text.

Where the result departed from the design: when the clock is behind a just-restored archive, recording pauses rather than rebasing. A wrong clock therefore loses new minutes, never saved ones. The absent-lifetime cap trades exact Since-start totals for continued counting, but only on machines that start and exit more than 1,024 processes in one session. Each fix has a focused regression test. The UI benchmark was not rerun for these changes.

