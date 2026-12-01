# Disk Speed Test

**Tools → Disk Speed Test…** opens a standalone, single-instance window. Select a ready local fixed or removable drive and a file size of 256 MiB, 1 GiB, or 2 GiB. The Windows volume is preferred when available and the initial file size is 1 GiB. The window shows available space before starting and checks again on each run. A completed result can be copied or rerun.

## Measurement

WinMon writes a temporary file in a new scratch directory on the selected volume, then reads it from the beginning. Transfers use 1 MiB sequential blocks, one operation at a time, with unbuffered Windows file I/O and write-through requested. Each phase measures elapsed time separately and reports decimal MB/s for the full phase. Device caches, firmware, concurrent workloads, and the file system can still affect results.

Stop cancels between I/O operations. Closing the tool during a test requests the same cancellation and waits for cleanup. The file handle uses delete-on-close and WinMon removes the scratch directory when the run ends. A drive that denies scratch-directory creation or does not support the requested I/O returns an error.

## Result

The shared plot uses the same zero-based MB/s scale on both sides. The left orange axis maps to the solid read trace and the right blue axis maps to the dashed write trace. Both traces align to zero elapsed time in their own phase. The initial interval average is drawn from the origin, and each trace ends at its last measured sample. The time axis ends at the first tick at or beyond the longer phase. The throughput axis rounds up to a tick after allowing 5% headroom above the higher peak.

The implementation keeps the approved combined chart, with theme-aware WinMon accents and dynamic axes for actual samples.
