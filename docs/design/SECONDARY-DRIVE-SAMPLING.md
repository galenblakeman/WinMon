# Secondary-drive sampling outside the desktop

WinMon's desktop sampler already follows the primary and secondary volumes selected in Settings. The standalone MCP host and the machine-wide background collector need their own stable choices because neither shares the desktop sampling session.

## MCP

At startup, MCP reads `PrimaryDrive` and `SecondaryDrive` from the installed desktop settings in `%LOCALAPPDATA%\WinMon\settings.json`. It accepts drive-letter roots only, removes a duplicate secondary choice, and otherwise lets the Windows sampler fall back to the system volume. The choices remain fixed for the server lifetime, so changing them requires restarting the MCP client session.

This keeps live MCP snapshots aligned with the desktop without taking a dependency on WPF preferences. `MonCore.Headless` receives the two optional drive names through its existing `SamplingOptions` boundary.

## Background collection

The collection service runs without an interactive user's preferences. It samples the Windows volume plus the alphabetically first other fixed volume. It discovers that secondary volume at service startup and again after resume, when the available-device set may have changed.

Background and desktop history can therefore describe different secondary volumes. Responses retain the volume label so callers can distinguish them instead of merging the readings as if they came from one device.

## What landed

MCP startup now validates and forwards the desktop drive letters to `HeadlessRuntime`. The collection service selects and resamples a machine-wide secondary fixed drive, and its recorder treats a secondary-disk reading as useful data even when the primary disk is unavailable. Tests cover settings parsing, live snapshot projection, fixed-drive selection, resume discovery and secondary-only recording.

The implementation departs from desktop selection for the background service by design: a Windows service has no single interactive user's settings. Portable desktop settings are also outside the standalone MCP host's default data location; callers using a separate portable data set must supply explicit archive paths where the tools allow them.
