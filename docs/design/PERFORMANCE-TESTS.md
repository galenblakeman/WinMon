# Performance Tests

**Tools → Performance Tests…** opens one resizable window for CPU/GPU stress and memory, disk, and network speed. The sidebar keeps all four pages available. Each page owns its controls, measurement, charts, and results. The footer shows the selected page at rest and the running page during a test. Switching pages preserves the page and its result until the window closes or the test's existing reset rules apply.

A run owns the window's single run slot through cancellation and cleanup. Closing the window prompts for confirmation if a run is active. The window runs independently of the monitor in a single-instance WinMon process. The previous tool arguments select their corresponding pages and the general argument restores the existing selection. The CPU/GPU workload still uses its supervised worker process.

## What landed

The shared sidebar, page heading, scrollable body, and footer use WinMon's theme resources. Each page retains its existing measurement and copy behavior. The disk page displays the median of completed passes during a run. The mockup showed a previous disk result available during a new run. Copy follows each test's existing availability rules. The disk smoke switches to Memory mid-run, verifies that Memory cannot start, stops Disk through the shared footer, and checks that returning to Disk reuses the same page. A separate case declines the close prompt, then confirms it and holds cleanup to verify the window closes only after the run ends.
