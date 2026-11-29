# Remember preferences per chart type

Each chart view remembers its own checked resources and time range. Each Focus resource has its own configuration. The selected view returns after restart. Logical processors always enables CPU and has no resource controls.

Focus starts with only the selected resource, keeps it checked and disables its checkbox. When the chart has no lower lanes, the focused resource uses the full plot height. Disk Focus always includes its throughput and response-time lanes.

Switching chart types snapshots the outgoing configuration and restores the incoming one without changing sampling or history. The existing preference save lifecycle persists the configuration on Settings save, normal close, update restart and Windows session end; this does not add crash recovery or a new background writer. A range longer than the current retention falls back to two minutes without discarding the saved longer choice. An unconfigured second disk retains its checked state independently in every chart.

Settings → Appearance → Theme & Charts offers Reset chart view settings. Reset takes effect on Save and restores Overlay as the selected view, two-minute ranges and focused-resource-only selections for the Focus views. Ordinary Settings changes preserve chart choices made while saving.

## Storage and migration

`MonitorPreferences.ChartConfigurations` contains one `ResourceChartPreferences` per chart type and records the last Focus resource. `FocusChartConfigurations` stores the six individual Focus entries. `PreferenceStore.Validate` normalizes entries and snapshots the active fields, which remain at the top level for compatibility. Switching views snapshots the outgoing settings and restores the target entry. Older settings with a shared Focus configuration retain it for the last-used Focus resource. The other Focus entries start with the focused resource and a two-minute range. If the active secondary disk is removed, WinMon restores CPU Focus and retains the secondary disk's view settings.

## Requirements and verification

| Requirement | Status |
| --- | --- |
| Separate resource selections and range per view | Implemented |
| Separate configuration for each Focus resource and restored last chart | Implemented |
| Legacy migration and malformed-entry normalization | Implemented |
| Preserve temporarily unconfigured disk selections | Implemented |
| Localized Settings explanation and reset on Save | Implemented |
| Migration, restart, switching, reset and disk removal | Covered by `ChartPreferencesTests`, `ChartTypeSelectionCharacterizationTests` and `SettingsLayoutTests` |
| Focus-only chart rendering and resource selection on switching | Covered by chart smoke |

## Landed result and departures

The preferences model, store and MainWindow chart controls save each Focus view through the existing preference lifecycle. The Settings reset returns to Overlay and restores the focused-resource-only defaults for each Focus view.
