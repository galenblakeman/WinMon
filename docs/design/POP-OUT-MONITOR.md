# Pop-out Monitor

The row action opens a resizable desktop window with the target name, identity, status, and current readings above a chart. The monitor can stay visible while the dashboard is minimized or paused. **Always on top** starts off. **Pause view** holds the chart and the peak readings while current readings continue to update. The chart uses the dashboard’s Small multiples view, time guides, point selection, and series colors. CPU and GPU scale independently using the table history scale rule. Memory remains in the readout and peak row. Network and Process I/O appear when rate history is available.

## Target identity

- **Process** uses the exact process lifetime, including its start token and clock domain. When a live observation confirms exit, the window retains its final trace. A reused PID never contributes to that trace.
- **App group** uses the same executable key as Grouped Processes and Usage. Its process membership follows each observation, so a new instance of the same executable contributes to the same window.
- **Service** uses the SCM service name. A dedicated host can include its observed workers if Workers was enabled when the window opened. A service running in a shared host shows its identity and unavailable readings. Group headers representing several services can be expanded to reach individual service rows.

The monitor seeds its chart from the available session history and keeps a bounded window of target readings as new samples arrive. Compacted history may omit idle app members. The pop-out uses actual retained observations and leaves missing samples blank. Its ranges are independent of the main chart. Peaks use the selected chart range and show the observation timestamp on hover. A paused window holds a snapshot of the retained observations so its peaks stay stable even if the live history rolls past them.

## Reading definitions

CPU uses machine-wide processor capacity. The thread and handle counts sum the target’s current members, including service workers when enabled. Memory is private committed bytes divided by the sampled system commit limit. Its one-line readout shows the percentage and limit, and its tooltip names the system commit limit. **In RAM** shows the resident working set for a single process. A target with multiple processes omits that line because shared pages can be counted in more than one working set. GPU uses the busiest observed adapter and engine, summing member readings only for that adapter and engine. The window shows that engine and resolves the matching adapter name from the sample or by looking up the live hardware in the background. Unavailable readings are distinct from measured zero.

The Disk readout shows independent process read and write rates and their sampled peaks. The Process I/O lane draws Read solid and Write dashed on a shared bytes-per-second scale. These counters include file, network, and device operations. A reading or range with only combined I/O shows its total in the readout. Binary restart checkpoints preserve the combined value. Optional process network rates come from exact matching lifetimes in the aligned traffic observations and may lag CPU sampling. An app monitor can include matching owners from the traffic observation when CPU history omitted them. Valid rates and their peaks are marked approximate when some members or traffic observations are missing. Receive and send peak independently. They span adapters, so the chart uses the main chart’s throughput scale. A link-utilization percentage would require adapter-specific attribution.

## What landed

The mockup’s top gauges became a compact text readout with metric titles in the dashboard meter colors. The native window opens from Processes, Usage, and individual Services rows, and from **More** in the Processes action bar. It shares the existing sampler and chart renderer, and WinMon subscribes to updates only while a pop-out is open.
