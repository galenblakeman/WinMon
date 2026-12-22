# Reliability in History

History listed Windows events only for the minutes held in detailed history. Ask AI and MCP could count crashes and
System events over days, but the window had no view of them.

## Design

- History gains a **Reliability** tab with **Last 7 days** and **Last 30 days**. It lists app crashes, apps that stopped
  responding, unexpected shutdowns, disk and storage errors, and file system errors, newest first.
- `WindowsHistoryEventReader` supplies the events. Crashes and hangs use `ReadCrashes`, as Ask AI does. The System log
  gets its own narrower query, because the existing one stops at 250 events of every kind and routine update events could
  push an older shutdown out of a 30-day list.
- `SystemEventSummary.Classify` decides which System events count, so the tab and Ask AI agree on what a disk error is.
- Windows records one unexpected shutdown twice, as Kernel-Power 41 and EventLog 6008. The tab joins the two when they
  were written within five minutes and keeps the 6008 text, which names the time the PC went down.
- Both events are written when Windows next starts, so the row says that its time is the restart.
- The coverage line is explicit. It says when a log starts after the period, was unreadable, timed out or reached the
  2,000-event limit. An empty list says that nothing was found in the records read, not that nothing happened.
- Reading runs on a worker when the tab opens, the range changes or Refresh is clicked. Closing the window or leaving the
  tab cancels it. Nothing is stored.

## What landed

Everything above. Event messages appear in the list as Windows wrote them, in the Windows display language.
