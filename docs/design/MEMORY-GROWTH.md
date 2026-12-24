# Slow memory growth

Capture rules catch a fixed memory threshold, and Usage totals CPU, I/O and GPU time. Nothing showed that a process
had climbed from 400 MB to 3 GB over two days.

## Design

- **What is measured:** private committed memory (`PrivateBytes`), which every sample already holds. Working set falls
  when Windows trims a process, so it can hide a leak.
- **Per process lifetime, not per app.** An app's total rises whenever it opens another process. Growth inside one
  running process does not have that explanation. History ends when the process exits, because its memory is returned. After a restart, a saved process is listed only once it is seen running again.
- **One low per hour.** `MemoryGrowth` reads the live sample once a minute and keeps the lowest value of each hour, for
  up to 168 recorded hours (7 days). Peaks that are freed again, such as garbage collection, do not count.
- **What counts as growth.** The first recorded hour (startup) and the hour in progress are ignored, and at least 12
  hours must remain. The period is split into thirds, and all of these must hold:
  - the median of the last third is at least 100 MiB and 25% above the median of the first;
  - each half of the rise contributes at least a quarter of it, so a single jump does not count;
  - every hour in the last third is above every hour in the first, and no hour between them falls below the first
    third's median, so memory that is given back along the way does not count.

  If the whole period does not qualify, the latest 24 recorded hours are tried, which finds a process that was steady
  for days before it began to grow.
- **Storage:** `memory-growth.json.gz` beside settings, written through `GzipJson` when an hour starts and on exit. It
  follows the Usage archive's writer lock, checkpoint task and shutdown path. An unreadable file is preserved and not
  replaced. It holds process names, IDs, start times and hourly values, and no paths.
- **Where it shows:** **Tools → Memory growth** lists growing processes, largest first, in the existing properties
  window. The live Usage tab adds a one-line notice while there are any.

The wording says memory kept growing and never calls it a leak: a cache that is still filling looks the same.

## Result

Landed as designed. The rule that no middle hour may fall back to the starting level was added after a test showed the
24-hour check accepting a daily cycle. With 850 processes the recording costs about 0.1 ms a minute; see
[the measurements](../PERFORMANCE-HISTORY.md#slow-memory-growth-december-24-2026).

## Not included

Alerts, handle counts, history for processes that have exited, and the CLI, MCP and Ask AI.
