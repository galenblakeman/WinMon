# Activity counts

Selected on 2026-10-25: use the space the **Hide actions** toggle left at the right end of the activity tab strip for the machine's process, thread and handle counts.

## Behavior

- The strip reads `Processes 312 · Threads 4,812 · Handles 152K`, with muted labels and values in the text colour.
- The counts come from the system-wide `ProcessCount`, `ThreadCount` and `HandleCount` in `ResourceSample`, which the CPU detail tooltip already shows. They are not sums of the table's rows, which leave out compacted and inaccessible processes.
- They follow the sample the table shows: live, or the captured moment in Capture mode. The top readouts stay live, as before.
- Values below 100,000 are shown in full. Larger values are shortened to thousands (`152K`) or, from 999,500, to millions with one decimal (`1.2M`). The tooltip and accessible name give exact values.
- An unavailable reading shows a dash.

## Landed

`MainWindow.xaml` adds the `SystemCounts` text, which binds its labels to the existing `ProcessesHeading`, `Threads` and `Handles` strings, so no translations changed. `MainWindow.Processes.cs` updates the three value runs only when a count changes, and `MainWindow.Details.cs` formats them (`CompactCount`, `ExactCount`). `MetricDetailsTests` covers the formatting thresholds, and the feature smoke checks that the strip shows live values and renders it in the action drawer captures.

A failed live sampling pass clears the live counts. While inspecting a retained sample, its recorded counts stay visible; the feature smoke checks both states.

## Departures

- The `K` and `M` suffixes are not translated, matching the network gauge's scale label.

## Tab-specific update (2026-10-26)

The right summary now switches with the activity tab. Processes retains the three machine counts. Services shows Total and Running from the selected service frame, counting individual services within shared hosts; unavailable frames show dashes. Usage shows Total tracked app groups and Active groups with at least one running process, using the live ledger even while inspecting a capture. Each summary has compact visible values, exact tooltip and accessible name. Service and Usage smoke checks cover the switched summaries.

The [shared Activity search](ACTIVITY-SEARCH.md) occupies the old stats position. The active tab now shows its stats at the right of its toolbar, one row below Search.

The Activity toolbars place their controls on one row. The right-aligned summaries use the remaining space and end with an ellipsis when they are too long. Their tooltips and accessible names provide exact counts. Usage scales its controls down only when the controls themselves exceed the available width, such as with the archive date picker and longer translations.

The Activity header places a single **Top** dropdown immediately left of Search. The selection applies to Processes, Services, Connections, and Usage. Existing profiles start from the saved Processes limit. Each view keeps its own **Sort by** metric and filters in its toolbar. Search can narrow as the window shrinks. Capture keeps the dropdown read-only on Processes and Connections, which use their fixed capture limits.
