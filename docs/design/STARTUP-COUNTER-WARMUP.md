# Startup counter warm-up

On a fresh Release process, the first memory pressure query spends about 200 ms registering PDH counters. The ordinary sampler tick can use a provider already prepared by opening a temporary query and registering the paging-read counter while WPF starts.

WinMon starts the warm-up after claiming the main instance and handling setup-only commands. A below-normal priority background thread owns and disposes its temporary query. The UI continues opening the window, and the sampling thread keeps its own query, first-sample baseline, and error recovery.

The implementation uses the low-priority variant. Experiments with the ordinary thread pool improved the first memory read but delayed CPU and process readings in most paired launches. The [performance history](../PERFORMANCE-HISTORY.md#windows-performance-counter-warm-up-november-28-2026) records the startup comparison and its limits.
