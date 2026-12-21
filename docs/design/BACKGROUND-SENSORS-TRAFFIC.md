# Background sensors and per-app traffic

## Problem

Background collection recorded CPU, memory, the system volume, one adapter and GPU use. Temperatures, fans and per-app network traffic existed only while WinMon was running, so overnight heat or a background upload left no record.

## Decisions

- **Sensors:** record everything the trend archive already stores, plus the CPU fan. Windows-native readings (CPU performance limit, GPU thermals, disk temperatures) come from the existing sampler. CPU temperature and fans come from the hardware sensor service.
- **Traffic:** hourly received and sent bytes per app, kept for seven days, with no new UI. Ask AI and MCP read it.
- **Visibility:** each Windows account reads only its own apps. System processes and other accounts are readable only by administrators.

## Design

### Service access

The collector runs as `NT SERVICE\WinMonCollection`, whose SID is fixed and can be registered only by an administrator. `ProtectedServicePolicy.WithCollector` adds that SID to the Sensor and Network services' allowed users, so `allowed-users.json` doesn't change. Clients open the service to start it or confirm that it runs, so the Sensor and Network setup helpers also grant that SID the same query and start rights on the service object as a provisioned user. Existing installations get that grant when those services are next installed, repaired or updated, which the in-app update does together with the collector. The Network service normally requires an elevated administrator for `subscribe-all`; it also accepts the collector SID. Both services stay optional: a missing, stopped or outdated service clears the reading, logs once and is retried after a minute.

### Sensors

`WindowsResourceTrendSampler` no longer skips the processor performance limit, GPU thermals or disk temperatures in trends-only mode. Clock speed and thermal-zone lists are still skipped, because the archive does not keep them. `CollectionSensorReader` polls the Sensor service every two seconds and passes fresh CPU temperature and fan readings into the sample. Trend archive schema 4 adds `CpuFanRpm` (the first CPU fan, identified by sensor ID) and reads schemas 1–3. Longer trends shows it as **CPU fan**.

### Traffic

All-process snapshots now carry each lifetime's owner SID and image path, resolved once by the LocalSystem service. The per-account view omits both. `CollectionTrafficRecorder` differences counters per lifetime within one service generation and adds each interval to a portable `AppTrafficArchive`:

- 169 UTC hours, each with observed seconds, an incomplete flag, and received/sent bytes per image path.
- The 100 busiest apps per hour plus an **Other apps** row. Gaps stay absent rather than zero.
- `app-traffic-<SID>.json.gz` per user account and `app-traffic-system.json.gz` for every other owner.
- Files are created with a protected DACL: Administrators and SYSTEM full control, the collector Modify, the account Read. The service cannot change permissions later, and the atomic rename keeps them.
- Checkpoints every five minutes and on stop; failures set the health flag. Damaged files are set aside as `.invalid-<guid>`.
- **Clear background history** and uninstall-with-delete remove the files and their temporary snapshots.

`BackgroundAppTraffic` merges every file the caller can open and counts refused and damaged files. MCP `get_background_app_traffic` and Ask AI questions about past hours ("last 3 hours", "overnight", "while WinMon was closed") use it.

## What landed

- Commits: native temperatures and limits; collector access to the Sensor and Network services; sensor reader; CPU fan in Longer trends; owner and path in all-process snapshots; per-account traffic archive; MCP tool; Ask AI past traffic; text and docs.
- Privacy wording in the installer, Settings and [installer note](INSTALLER-BACKGROUND-COLLECTION.md) now names per-app traffic and who can read it.

## Where the result departed from the design

- **No `CaptureMetric.CpuFan`.** Every capture metric must have a capture rule, and a fan rule was out of scope. As a result Ask AI history and charts don't offer the fan; Longer trends and MCP `get_resource_trends` do.
- **Recent history has no fans.** `RestartHistory` doesn't store fan readings, so the one-hour startup import has none; minute trends do.
- **Intervals are not split at hour boundaries.** A two-second interval counts toward the hour it ends in.
- **Calendar ranges are not answered from traffic.** Ask AI answers rolling ranges, overnight (12 hours) and "while closed" (24 hours), not "yesterday" or "today", because UTC hour buckets don't align with every time zone's days.
- **Service object rights were missed at first.** The plan assumed the setup helpers needed no change; unit fakes hid that the collector could not open the Sensor or Network service to confirm it was running. The helpers now grant it.
- **Not verified with installed services.** The collector reading sensors and traffic as `NT SERVICE\WinMonCollection` is covered by fakes and unit tests only. Installing all three services needs administrator approval, and sustained service CPU and memory have not been measured.
