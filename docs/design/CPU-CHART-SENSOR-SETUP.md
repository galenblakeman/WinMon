# Chart readouts and CPU sensor setup

Remove the readout row above the plots across all Full-window chart modes, including the **CPU 80%** and **Temperature unavailable** readouts shown in Focus: CPU. The gauges already show current CPU, memory, disk, network, and GPU values. Let the plot start directly below the chart toolbar, with the reclaimed space available to the plot.

Keep axes, scale labels, and series identifiers needed to read the plot, including the distinction between CPU activity and kernel activity. Keep exact readings for a selected chart sample in the existing inspection UI. Put the chart resource toggles in a popover under the existing gear, with resource names and visibility controls. This keeps chart selection available without reserving a row above the plot.

## Focus: CPU setup banner

The Full window's live **Focus: CPU** chart adds a banner between the toolbar and plot when hardware sensor monitoring is off and the edition supports setup. Match the Connections prompt with the status and benefit on one line, a standard Enable button and a dismiss button on the right. The banner is 28 DIPs tall when the text fits, with 2 DIPs above and 4 DIPs below. At narrow widths, the text wraps and grows the banner while the 24-DIP buttons stay on the right. The banner collapses completely in other chart modes, frozen captures, History, and the Store edition.

```text
Chart  [Focus: CPU ▾] [⚙]    [Live] [Capture] [Auto]    [2m] [10m] [30m]
┌────────────────────────────────────────────────────────────────────────────────────┐
│ Hardware sensors are off   Show CPU temperature on this chart. [Enable sensors] ×  │
└────────────────────────────────────────────────────────────────────────────────────┘
                            CPU activity plot
```

Use the monitoring preference to decide whether the banner appears. If monitoring is enabled, the plot follows the toolbar even when a sample has no temperature reading or the sensor service is starting. Plot available temperature samples and leave gaps for missing readings. Keep setup and repair status in Hardware sensors settings.

## Settings handoff

1. **Enable sensors** opens **Settings → Hardware sensors** and focuses **Enable hardware sensors**. The tooltip reads **Open Hardware sensors settings**.
2. The user checks **Enable hardware sensors** and chooses **Save**. The existing Settings flow handles administrator approval, PawnIO setup, and any required restart.
3. On success, collapse the banner and keep the current chart focus and time range. If the user closes Settings with monitoring still off, return keyboard focus to **Enable sensors**. If the banner disappears, return focus to the chart toolbar.

## What landed

The Full chart uses an on-demand resource popover under the gear and shows the Connections-style setup banner only for live CPU Focus with monitoring off. Focus temperature labels identify the trace inside the chart. Exact values remain available in sample inspection. The banner opens Hardware sensors and focuses the monitoring checkbox.

The gear popover starts closed on launch and opens on demand. Existing saved chart resource selections and time ranges carry forward.

The hardware sensors dismissal persists independently of the Connections dismissal. Keyboard focus returns to the chart selector after dismissal, and Hardware sensors remains available in Settings.
