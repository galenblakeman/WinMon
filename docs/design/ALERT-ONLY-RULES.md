# Alert-only rules

Every automatic capture rule saved a report and an incident. There was no way to be told about something without filling
the reports folder, and no rule for a drive running out of space, a service stopping or an app closing.

## Design

- Each existing capture rule gets an **Alert only** choice. When such a rule fires, WinMon shows a notification and saves
  no report, incident, disk trace or chart marker. Thresholds, durations, re-arming and the cooldown are unchanged.
- A new **Alerts** tab holds three conditions that only ever notify: free space on the primary or secondary drive below a
  number of GiB, an app exiting, and a Windows service stopping. Each needs its condition to hold for a number of seconds.
- `AlertRules` in MonCore decides when a condition fires. It reads the live sample and service frame the capture rules
  already receive, so nothing new is sampled.

| Condition | Fires when | Can fire again when |
| --- | --- | --- |
| Free space | The configured drive stays below the limit | Free space has stayed 10% above the limit for the same duration |
| App exited | The app was seen running, then no process matches | It has been seen running again |
| Service stopped | The service was seen running, then reports Stopped | It has been seen running again |

- The existing **Wait at least** setting is the cooldown for each alert too. If a condition holds when the wait ends, the
  alert is shown then.
- An app or service that was not running when WinMon started does not alert until it has been seen running.
- A sampling gap, an unreadable process list, an unavailable service list or a missing free-space reading breaks the
  count. None of them counts as an exit or a stop. If a path rule meets a process with the right name and an unreadable
  path, the reading is unknown.
- Alerts and capture rules match an app the same way. While sharing that code, one gap was closed: `editor.exe` now also
  matches a process whose path Windows does not reveal, as `editor` already did.
- **Alert only** rules and alerts always notify, whatever **Show a notification when a capture is saved** says. They skip
  the one-minute limit on capture notifications, because a skipped alert would leave nothing behind. Alerts from the same
  sample share one notification.
- Windows can hide notifications, for example during Do not disturb, so the **Auto captures** menu lists the last ten
  alerts since WinMon started. They are not saved.

## Settings file

Both additions are optional properties: `AlertOnly` on a rule, and a separate `Alerts` list. Older settings files open
unchanged. The conditions are not new `CaptureMetric` names, because an older WinMon rejects a settings file or incident
with a metric name it does not know. An older version ignores both additions, so its **Alert only** rules save captures.

## What landed

Everything above works as designed, with these details settled while building:

- The extra **Alert only** column left no room for rule names in narrow German. Below 420 DIPs of table width, each
  built-in trigger now puts its name on a row above its values. Long names wrap at wider sizes.
- A name typed in **Alerts** but not added is added when Preferences is saved, so it is not lost.
- Alert text uses GiB like the setting. The app's usual byte text is decimal, and showed a 20 GiB limit as 21.5 GB.
- Ask AI and the MCP `get_capture_rules` tool list alerts and mark **Alert only** rules. Ask AI does not draft them.
- The three new conditions cannot save a capture. They would need new trigger names in incident files, which older
  versions could not open.
- The capture smoke raises a low-space and an app-exit alert from sample data and checks that no report or marker is
  made. It does not check the Windows notification itself.
