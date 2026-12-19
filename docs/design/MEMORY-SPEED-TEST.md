# Memory Speed Test

Tools → Memory Speed Test opens a standalone window in the current WinMon theme. Starting a second copy activates the existing window. The benchmark starts on demand and runs with one worker thread. Stop test or closing the title bar cancels the run. Copy result copies the completed medians and run settings as plain text.

## Measurement

The test checks for at least 2 GiB of available physical memory before allocating two 256 MiB buffers. It touches the pages and warms up the bandwidth loops before timing. Each of ten bandwidth passes scans the source with SIMD, fills the destination and copies the source to the destination. The read loop loads four vectors per iteration into independent sums, then combines the sums after timing. Read and write count one buffer's worth of logical bytes and copy counts bytes both read and written. The shared chart plots effective decimal GB/s by completed pass.

Latency uses the source buffer as a shuffled cycle with one link per 64 bytes. Each load provides the address index for the next. After warming up that loop, the test measures ten batches of one million dependent loads and reports the median nanoseconds per load. Both bandwidth and latency medians average the two middle measurements after sorting. Allocation, buffer initialization and chain construction are outside the measured intervals.

The readings reflect the CPU, runtime, cache and memory configuration under the current system load. The fixed 256 MiB buffer can overlap substantially with last-level cache on some machines. Repeat comparisons under similar system load and power settings. The benchmark measures speed and does not check memory for errors.

## What landed

The window follows the standalone Network Speed Test pattern, with the theme accent on Start test and the two actions at the lower right. The table contains four median results. The chart shows bandwidth only, on a common scale. The settings line reports buffer size per buffer so that the size of the latency working set is clear.

The smoke waits for the first timed latency pass before stopping the benchmark. It verifies that subsequent latency passes are skipped and that a fresh run can complete.

The smoke separates latency cancellation, completed readings, and copied results. The focused run produced the same output files and reduced the highest measured CRAP in its source file from 34.27 to 16.40.
