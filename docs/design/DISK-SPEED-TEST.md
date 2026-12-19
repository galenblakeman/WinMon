# Disk Speed Test

**Tools → Disk Speed Test…** opens a standalone, single-instance window. Select a ready local fixed or removable drive, a file size of 256 MiB, 1 GiB, or 2 GiB, and 1, 3, or 5 passes. The Windows volume is preferred when available. The defaults are 1 GiB and three passes. The window shows available space before starting and checks again on each run.

## Measurement

Each pass writes a fresh temporary file in a new scratch directory on the selected volume, then reads it from the beginning. Transfers use 1 MiB sequential blocks, one operation at a time, with unbuffered Windows file I/O and write-through requested. Each phase measures elapsed time separately and reports decimal MB/s for the full phase. Passes run in sequence and each file is removed before the next pass, so three 1 GiB passes write and read 3 GiB each and need scratch space for only one file. Device caches, firmware, concurrent workloads, and the file system can still affect results.

Stop requests cancellation of the pending I/O and prevents the next block from starting. Closing the tool during a test requests the same cancellation and waits for cleanup. WinMon keeps the I/O buffer alive through completion, including when a storage driver delays cancellation. The file handle uses delete-on-close and WinMon removes the scratch directory at the end of each pass. A drive that denies scratch-directory creation or does not support the requested I/O returns an error. A stopped or failed run reports how many passes finished and keeps their results for inspection and copying.

## Result

The summary shows the median and minimum–maximum speeds for sequential read and write across completed passes. With an even number of completed passes, the median averages the middle two speeds. **Copy results** includes the summary and one row per completed pass.

The chart follows the active pass while running. Afterwards **All passes** overlays the completed passes on shared time and throughput axes. Each pass has its own color, with solid lines for reads and dashed lines for writes. Selecting a pass in the legend highlights both of its traces and dims the others while keeping the axes fixed. Selecting **All** in the legend clears the highlight. The chart selector also offers individual passes with axes fitted to the selected pass.

Both phases start at zero elapsed time. The initial interval average is drawn from the origin, and each trace ends at its last measured sample. The time axis ends at the first tick at or beyond the longest visible phase. The throughput axis rounds up to a tick after allowing 5% headroom above the highest visible peak.

The implementation keeps the approved combined chart, with theme-aware WinMon accents and dynamic axes for actual samples.

Free-space queries run in the background and the window ignores replies for an old selection. The disk worker uses one overlapped Windows request at a time so Stop can request cancellation without changing queue depth.

The smoke separates pass counts, chart selection, Stop, close confirmation, and scratch-file checks. The focused smoke kept the same output files and reduced the highest measured CRAP in its source file from 72.62 to 25.56.
