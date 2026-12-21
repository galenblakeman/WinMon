# MonCore audit fixes

## Sampling and captures

Keep up to 120 pending frames between collection and delivery. Overflow drops the oldest pending frames. The drain records one gap at the latest discarded observation before recording the surviving frames. The gap enters aligned resource, service, connection, and enabled Usage histories and breaks automatic capture runs. Each drain takes at most 120 pending frames before yielding to another callback.

Capture rules evaluate the requested resource on non-gap frames. A missing system CPU reading breaks a CPU rule, while available memory, disk, network, and GPU readings can still complete their own runs.

Use the reported interval duration to weight process and machine CPU in process rankings. A sample without duration metadata uses the nominal one-second weight. An explicitly unavailable process CPU reading supplies no weight for that process. A missing process row still supplies zero activity across that interval, as compacted history requires.

## Usage and trends

When a Windows lifetime's path first becomes available, route future activity to the path-keyed Usage row. The old name-only row can include multiple executables, so leave earlier activity there. Restored ledgers use the existing stored name and key to identify name-only rows.

Keep the 35-day in-memory Usage window and the 32 MiB file limit. Encode the newest contiguous sequence of complete days that fits, and atomically publish it in the existing JSON format. If the newest day alone cannot fit, preserve the prior file and surface the save failure through the existing path.

Historical trend reads select buckets from their requested window. Ingestion owns retention, so a historical query leaves newer buckets available for later reads and saves.

## What landed

The six changes landed in MonCore. Regression tests cover archive retention, recovered paths before and after ledger restore, capture rules on partial frames, unequal ranking intervals, historical trend reads, and ordered delivery after queue overflow. The Usage file format and public signatures are unchanged.

## Second audit (December 21, 2026)

A later audit of `src/MonCore` found thirteen issues. All landed with focused tests:

- GPU power percentages keep values above 100%, up to what restart history can store.
- A damaged string length in a restart-history header now rejects the file instead of throwing.
- Incident summaries take the peak and its time from one shared helper, so ties pick the same sample everywhere.
- Service rankings weight CPU and I/O by interval seconds, like process rankings. Process I/O is time-weighted too.
- CSV traffic owners and `ConnectionQuery` traffic readings join by full lifetime identity, including Unix lifetimes.
- Over budget, `ConnectionHistory` keeps the oldest captures as traffic-only baselines instead of dropping them.
- The desktop Connections search uses `ConnectionQuery.Matches`, so it also finds flow addresses, like the CLI, MCP and Ask AI.
- Incident validation rejects two readings for one lifetime even when their paths differ.
- `BoundedStream` replaces three size-limited stream copies and bounds reads as well as writes.
- `AtomicFile` replaces six temp-file-flush-rename copies. `RestartHistory` keeps its own save for its deadline check.
- Small duplicates now call `ProcessValue` and `SampleKey.Matches`. `ConnectionTrafficTotals.Moment` keeps its millisecond rounding, which a test pins.
- Resource trend pruning walks to the newest bucket only after a clock change.
- `ProcessNetworkSession` copies an absent lifetime's reading only when it still has rates.

Departures: groups with traffic but no endpoints still get no desktop row, unlike `ConnectionQuery`. No before/after performance numbers were recorded for this pass.
