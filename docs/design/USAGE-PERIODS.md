# Longer Usage periods

Ask AI and MCP can total app usage over the last 12 or 24 hours and 30 days. The Usage tab only offered the session,
one calendar day and 7 days. This note adds the missing periods to the tab from the same saved files.

## Design

- **Period** gains **30 days**, **Last 12 hours** and **Last 24 hours**. The existing choices keep their order.
- **30 days** is a calendar period like 7 days: it ends on the chosen date and reads `UsageArchive`, which keeps 35 days.
- The trailing periods read `RollingUsageArchive`, the minute file Ask AI and `get_rolling_usage` use. They end at the
  last completed minute and need no date picker.
- Saved minutes hold each app's CPU time, I/O and GPU time. They have no machine total and no process counts, so
  **Share**, **Processes** and **Not attributed** show a dash. CSV leaves those cells blank, and Copy leaves the
  machine total out.
- The app's icon, publisher, App or Background kind and last activity come from the daily archive for the same dates,
  so **App Only** and **Open File Location** still work.
- The notice gives the end time and the recorded minutes. A period with no saved minutes says so and is not zero.
- The total is summed when a minute completes, not on each tick.

## Alternatives not taken

Adding machine totals and process counts to the minute file would fill the empty columns, but only for minutes recorded
after the update. The file format is unchanged.

## What landed

Everything above. The existing calendar notice said "weekly process counts"; it now covers any period of several days.
