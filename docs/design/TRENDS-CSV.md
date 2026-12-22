# Longer trends CSV

Export CSV covered detailed history, processes, services, connections and usage. The minute averages in **History →
Longer trends** could be read in the window but not saved.

## Design

- **Export CSV** sits beside the trend navigation. It writes the source and range on screen, for every resource the
  window offers, so one file answers questions about any of them.
- The file has one row per minute and resource: `minute_utc, resource, average, minimum, maximum, peak_utc,
  observed_seconds, device, break`. Resource names carry their unit, such as `cpu_percent` or `memory_used_bytes`.
- Long rows keep each resource's own device, coverage and peak time. Wide rows would need seven columns per resource.
- A minute that spans a device or clock change has no plotted value, so its readings are blank and `break` says why.
- Temperatures and thermal limits have a blank average. The archive keeps their minimum and maximum only, and the
  chart plots the maximum.
- Minutes without readings have no row. They are not written as zero.
- Sensor readings are left out while temperature charts are off, as in the window.
- The buckets are copied before the save dialog's write starts. Closing WinMon waits for the write, as it does for the
  main export.
- Network probe results stay in the window. They are counts per target rather than one reading per minute.

## What landed

Everything above, through `CsvExport.WriteTrends`.
