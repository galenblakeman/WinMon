# Freeze detection

WinMon recorded what a PC was doing, but not that an app had stopped responding. A frozen app is often idle, so no
resource rule notices it, and Windows logs a hang only when the app is closed or reported.

## Design

- Each live sample records whether a process owns a window Windows considers hung. The window scan that already decides
  **Windowed** or **Background** calls `IsHungAppWindow` for each visible, unowned window. It reads state Windows already
  keeps and sends the app no message, so a frozen app cannot hold up sampling.
- Windows marks a window after it has handled no input for about five seconds. WinMon uses that judgement, so it agrees
  with the "(Not Responding)" title. It cannot see shorter stalls.
- The process row shows **Not responding** in place of **Windowed**, live and when a past moment is selected. A grouped
  row shows it while any current member is frozen.
- A new built-in trigger, **App not responding**, is off by default. It fires when one app stays marked for a number of
  seconds, 3 by default, so the first capture comes about 8 seconds into a freeze. It uses the existing report, incident,
  chart marker, notification, **Alert only** choice, cooldown and re-arming.

False alarms are limited in these ways:

- Windows of Store apps that Windows suspends stay visible to the scan but are cloaked. They are skipped.
- An app suspended through WinMon is stopped on purpose and does not count.
- A sampling gap or an unreadable window list breaks the run. Neither counts as a freeze or as a recovery.
- An app must respond for the same number of seconds before it can fire again. A reused process ID starts a new run.

## Stored data

- The rule is a separate `NotResponding` property in the settings file, not an entry in `Rules`. An older WinMon rejects a
  rule list containing a metric name it does not know, but ignores an extra property.
- An incident the rule saves names the new `AppNotResponding` trigger, so older versions cannot open it.
- Restart history moves to format 8. The state is one more bit in the existing window byte, so files do not grow.
  Formats 1 to 7 still read. An older version does not read format 8, as with earlier format changes.
- The incident timeline opens on CPU, because a freeze is not a reading of any one resource.

## What landed

Everything above works as designed, with these details settled while building:

- The first design left the state out of restart history. The history tests require every process field to survive a
  restart, and without it a past freeze would lose its label after an update.
- Process rules had shared one set of runs. Each rule now keeps its own, so a busy process and a frozen one do not affect
  each other.
- A .NET app that waits on an event in its UI thread still handles some messages, so Windows may not mark it. The test
  that freezes a real window has to block it with a sleep.
- `get_capture_rules` and Ask AI list the rule. Ask AI does not draft it, and MCP `list_processes` does not report the
  state.
- WinMon does not measure how long a freeze lasted.
- The capture smoke freezes an app in sample data, then checks its marker and report and renders its row. It does not
  freeze a real app. An integration test does that.
