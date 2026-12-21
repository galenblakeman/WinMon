# CLI activity and recovery changes

`usage-history --file` requires an archive the CLI can open. The default archive path and the desktop writer retain their missing-file behavior.

Standalone activity reports count valid time for the selected source. Connections and Usage retain the latest frame, and Services also keeps the ranking window. Only Usage builds a ledger. Services shares its ordering between table and JSON, and reports format only the selected rows for the requested format.

`watch` keeps pending settings changes through failed writes. Retry delays start at five seconds and rise to one minute. Exiting gives pending changes one final attempt, and a successful save clears the warning.

A live settings flush defers for another debounce interval when another writer holds the lock. Explicit settings commands and the final flush still wait for up to two seconds to acquire it.

On `update install`, the CLI and MCP updater each prune their own installer downloads older than seven days. Cleanup leaves recent installers, portable ZIPs and unrelated files in place. The shared implementation also preserves a staged installer held open by another process.

All six audit findings landed. Scope for verification was the affected CLI and MCP tests and a synthetic before-and-after measurement of activity reports. The updater cleanup was exercised with staged files and a simulated release response. See the [performance history](../PERFORMANCE-HISTORY.md#standalone-cli-activity-reports-november-28-2026) for the measurement.

## December 21 follow-up

Incident capture continues when a reader holds an expired bundle open. Rotation protects the newest bundles, prunes other expired bundles, warns once while deletion is blocked, and retries on incoming samples. Incident reports show paging in reads per second and omit process contributors for paging and commit utilization. `settings show` signals a failed read with exit code 1 and empty stdout. Activity reports now aggregate frames as they arrive through the shared sampler, and report commands reuse the existing format option.

Regression cases cover open incident bundles, machine-level paging and commit readings, and unreadable settings. The [activity frame retention probe](../PERFORMANCE-HISTORY.md#cli-activity-frame-retention-december-21-2026) compares the existing and streaming collectors through the Connections command.
