# CLI investigations and retained recordings

The terminal shares WinMon's portable monitoring and investigation types. It can record an incident for the desktop History window, inspect a desktop incident from a script, and query persisted trends and recent observations without launching WPF.

## Incidents

`incident record` drives the dedicated sampling worker through MonitorSession. A single channel consumer drains sample deliveries. Manual recording retains a bounded sample window and selects the peak for the requested resource. Threshold recording evaluates one shared CaptureRules rule on uncompacted observations, then saves a window around its first firing. The capture strips socket details and excludes host-wide traffic, matching the desktop automatic incident retention policy. A bounded Application and System event query adds observed event coverage before save. The incident writer validates, bounds, compresses and atomically publishes the file.

`incident inspect` decodes a versioned recording with the shared reader. It uses IncidentTimeline for contributor ranking and observed comparisons and IncidentEventMapper for event placement and exact lifetime linkage. CLI threshold recordings carry optional trigger metadata with the metric, threshold, hold time, measured firing value and target or process identity. Inspection retains those details when the reader selects another observation. Scoped network thresholds are expressed in Mbps, matching the shared evaluator. JSON uses explicit raw units and represents unavailable observations with nulls.

## History and trends

The optional watch flags each acquire a separate writer lock. RestartHistory restores recent samples and investigation frames without restoring live network or Usage totals. ResourceTrendArchive continues the per-minute recording with a continuity break and checkpoints immutable snapshots off the terminal thread. Desktop and CLI write separate files. An independent reader can open either completed archive without deleting a live writer's temporary files.

`history investigate` can use a UTC peak timestamp from `history trends` and correlates retained detail with the current Windows event logs. `history export` uses the desktop CSV writer with a retained time window. Trends preserve device changes, collection gaps and the available peak timestamp. The native detail window can expire before a seven-day trend bucket does.

## Traffic

`traffic` connects to the existing authorized network service and uses MonitorSession's process-lifetime accounting. Application groups use a known executable path, with unknown owners kept by lifetime. The output has a separate schema from `connections`. Reports carry the measured interval and quality flags, distinguish partial sums from fully observed app rates through member counts, and withhold readings when the final observation is unavailable.

## What landed

The CLI writes reopenable incidents directly. `incident record` stops after one capture. `incident watch` keeps one headless session and retains recovery state across captures. One capture is pending at a time, with a 16-second cooldown for the shared rule, and the rolling lead-in remains available between incidents. On cancellation the watcher saves any window whose rule fired, using the observations already collected.

The recurring recorder requires an existing folder and holds an exclusive writer lock there. It publishes each bundle atomically, then prunes its oldest completed files by sequence, with a default of 20 and a maximum of 100. A restart reconciles retention if the previous run stopped between publication and pruning. Manual and desktop bundles use different names and are outside rotation. The WPF rule manager continues to handle multiple concurrent rules, notifications and companion text reports. Headless CPU package and secondary disk capture would need device and sensor configuration work separately.

Explicit detailed-history paths remain readable after the live window expires. CSV publication holds the source open against replacement, including through an alternate Windows path. Traffic coverage samples retain their counter-session ID when dropping per-process data, so one session contributes its full observed range.
