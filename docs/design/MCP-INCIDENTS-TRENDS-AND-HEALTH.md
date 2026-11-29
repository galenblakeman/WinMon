# MCP incidents, resource trends and live health

WinMon's desktop records evidence that can outlive a live MCP sampling session. Read-only MCP tools let an agent find past resource peaks, inspect a saved capture, and check a suspected storage or thermal bottleneck while it is happening.

- `list_incident_bundles` discovers filenames in a caller-selected folder. `read_incident_bundle` reuses `IncidentRecording.Load` and the desktop timeline and event mapping. The response pages observations and events independently and projects only the fields needed for investigation. Executable paths, event messages and endpoints are excluded. The existing 64 MiB file, 256 MiB decoded and 256 KiB MCP response limits apply.
- `get_resource_trends` reuses `ResourceTrendArchive` and opens the last completed checkpoint read-only. It returns one metric with a whole-window peak and coverage, UTC-minute pagination and available continuity markers. Thermal metrics use the archive's minute peaks. Internal device IDs stay private.
- `get_live_resource_health` uses the shared current Windows frame for CPU performance limits and GPU thermals. It opens an independent PDH query for one drive letter, so the requested drive does not change ongoing system snapshots. It uses the desktop's storage temperature query and, when enabled for the call, the same authenticated local sensor service and freshness validation as desktop CPU package temperature.

All four tools landed in the local stdio server, documentation and Claude diagnostics skill. Incident reads require an explicit local folder or path, and portable trend archives can be selected explicitly. GPU warning comparisons use the driver-reported threshold and the current available reading. Historical reads take no live sampling lease.
