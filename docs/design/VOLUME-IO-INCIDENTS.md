# Volume I/O incident traces

The desktop opt-in lives in automatic capture report options. Disk activity and average-response rules use the drive letter recorded on the triggering sample. A trace starts after the trigger, runs for up to eight seconds, and shares a single occupied session slot across incidents. Incidents on busy, unsupported, or inaccessible volumes retain a status. Windows requires the desktop app to run as administrator for this capture. The Microsoft Store build leaves the option disabled.

The collector checks the volume's single extent before and after tracing. A read or write contributes to the observed totals only when its physical disk and whole byte range fall within the extent. The process row requires the matching read or write initiation, issuer thread and timing, and a process lifetime observed via ETW. Boundary requests and events lost by Windows have separate counts. If ETW reports lost events, process rows are withheld. Row and request limits also make coverage partial.

The managed collection uses an 8 MiB ETW buffer budget, at most 250,000 received events and bounded request, process and result tables. Shutdown requests an early stop. The app bounds its wait for native cleanup and keeps the session slot occupied until the worker exits. The trace uses no ETL file. Abrupt process termination can bypass managed ETW cleanup.

## What landed

The optional trace summary is part of the existing incident format. It contains only process names and IDs, trace-local lifetimes, timing and counters. History opens a separate **Volume I/O** tab for the saved trace, including volumes that did not produce an attributed row.

The History view separates trace availability from rendering recorded attribution. Focused tests reopen complete, shortened, and busy traces and verify that changing the recording clears the previous coverage and process rows.

Focused capture tests cover drive letter and physical extent validation, cancellation before starting a session, and reader cleanup if stopping the session fails. Native event collection needs an elevated Windows session.

The implementation uses documented physical offsets and volume extents and the pinned TraceEvent parser's initiation and completion records. [Disk I/O events](https://learn.microsoft.com/en-us/windows/win32/etw/diskio-typegroup1) · [Volume extent query](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-ioctl_volume_get_volume_disk_extents) · [TraceEvent 3.2.8 parser](https://github.com/microsoft/perfview/blob/v3.2.8/src/TraceEvent/Parsers/KernelTraceEventParser.cs)
