# Pop-out Monitor

The row action opens a resizable desktop window with the target name, identity, status, and current readings above a chart. The monitor can stay visible while the dashboard is minimized or paused. **Always on top** starts off. **Pause view** holds the chart while the current readings continue to update. The chart reuses the dashboard’s Overlay and Small multiples views, time guides, point selection, and series colors.

## Target identity

- **Process** uses the exact process lifetime, including its start token and clock domain. When a live observation confirms exit, the window retains its final trace. A reused PID never contributes to that trace.
- **App group** uses the same executable key as Grouped Processes and Usage. Its process membership follows each observation, so a new instance of the same executable contributes to the same window.
- **Service** uses the SCM service name. A dedicated host can include its observed workers if Workers was enabled when the window opened. A service running in a shared host shows its identity and unavailable readings. Group headers representing several services can be expanded to reach individual service rows.

The monitor seeds its chart from the available session history and keeps a bounded window of target readings as new samples arrive. Compacted history may omit idle app members. The pop-out uses actual retained observations and leaves missing samples blank. Its ranges are independent of the main chart.

## Reading definitions

CPU uses machine-wide processor capacity. Memory is private committed bytes divided by the sampled system commit limit. GPU uses the busiest observed adapter and engine, summing member readings only for that adapter and engine. Unavailable readings are distinct from measured zero.

Process I/O includes operations beyond disk and has no per-drive attribution. The window shows its rate below the unavailable disk value. Optional process network rates come from exact matching lifetimes in the aligned traffic observations and may lag CPU sampling. They span adapters, so the chart uses the main chart’s throughput scale. A link-utilization percentage would require adapter-specific attribution.

## What landed

The mockup’s top gauges became a compact text readout with series checkboxes. The native window opens from Processes, Usage, and individual Services rows. It shares the existing sampler and chart renderer, and WinMon subscribes to updates only while a pop-out is open.
