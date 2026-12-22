# Top processes chart

The full-view chart can show *that* CPU spiked but not *which app* caused it. **Top processes** adds a chart type that stacks the five busiest apps over the chart range, so the cause of a spike reads at a glance.

## Design

- **Where:** a new entry in the existing Chart dropdown, after Logical processors. It shares the chart range, Live/Capture, selection, markers and keyboard navigation with the other chart types.
- **What it ranks:** the Processes sort, as the process sparklines do: CPU, memory, I/O or GPU. Thread and handle counts do not stack meaningfully, so those sorts use CPU. The chart has no resource choices, so the resource gear is hidden, as it is for Logical processors.
- **Grouping:** processes are always grouped by executable (`ProcessRanking.GroupKey`) with the Processes rules: CPU and I/O add up, GPU takes the busiest member, and memory sums private bytes, because shared pages make working sets overlap. A chart of individual browser processes would be unreadable.
- **Ranking and colors:** the five groups with the largest totals across the visible window get bands, colored with the first five chart palette resource colors so custom palettes and colorblind line patterns apply. A group keeps its color slot while it stays in the top five, and a newcomer takes the slot that was freed, so colors follow the app rather than its rank. Every other active group stacks into one **Other processes (N)** band.
- **Scale:** the tallest drawn column in the visible window rounds up to 1, 1.2, 1.6, 2, 2.4, 3.2, 4, 6 or 8 × 10ⁿ, capped at 100% for CPU. It first used the raw one-second peak with 1, 2, 2.5 and 5 steps, which left much of the plot empty on long ranges.
- **Data:** no new collection. Each in-memory `MonitorSample` already holds its compacted process list. Compaction drops processes with no CPU, I/O or GPU activity, which count as zero, but keeps only the 50 largest working sets, so memory's Other band can read low.

## Requirements and verification

| Requirement | Status | Evidence |
| --- | --- | --- |
| Group by executable, rank by window total, stack the rest as Other | Implemented | `TopProcessesChartTests` |
| A group keeps its color while it stays in the top five | Implemented | `TopProcessesChartTests` |
| Follow the Processes sort; counts fall back to CPU | Implemented | `TopProcessesChartTests` |
| Round scale; gaps break the bands | Implemented | `TopProcessesChartTests` |
| Localized labels, help and accessible reading | Implemented | `StringResourceTests`, chart help smoke |
| Chart selection, capture inspection and screenshot | Implemented | Chart smoke |
| Performance | Measured | [Performance history](../PERFORMANCE-HISTORY.md) |

## What landed and departures

`CpuGraph.TopProcesses.cs` draws the chart from `CpuGraph`'s existing dedicated-chart path, with cached pens, fills and labels and a shared point buffer. Each sample's grouped values are cached once per sort in a `ConditionalWeakTable`, so a redraw re-ranks window totals and averages the stack into 2px columns without regrouping every sample. `MainWindow` passes `MonitorPreferences.ProcessSort`, adds the dropdown entry and help text, and gives the chart an accessible name that reads each band's value.

The legend wraps to a second row when the apps do not fit, which the 600-DIP minimum width needs, and shortens names over 28 characters. Chart smoke renders the chart from native samples (`chart-topprocesses.png`).

Departures from the mockup:

- No CPU/Memory switch on the chart: it follows the Processes sort instead, so there is one sort control rather than two.
- No average/peak table under the chart: the hover tooltip and accessible name give each band's value at the selected moment.
- Clicking a band does not select that app in Processes; clicking selects the interval, as on the other charts.
- The History window's longer trends have no per-process data, so the chart covers only the main window's chart ranges.
