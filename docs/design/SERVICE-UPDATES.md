# Updating services with the app

Requested November 27, 2026. A 5.2.1 app showed no CPU package power because the installed sensor service was still 5.1.0. In-app updates replaced the app but left both services alone.

## Why services stayed behind

- Package power was an additive snapshot field, so the sensor protocol stayed at version 1. The app treated the 5.1.0 service as compatible and reused it.
- Setup ran only when no service answered or the protocol version differed.
- The silent in-app installer reinstalls a service only when its installer task was selected, and both tasks start unchecked.

## Design

- Setup's `install` operation already upgrades in place, with staging, rollback and a downgrade check. Nothing new is needed on the elevated side.
- The app compares the installed service file version (major.minor.build) with its own version. The check reads the file under Program Files, which needs no elevation, and only counts when the signed setup bundle is present.
- Explicit enable (Settings Save, Repair, and the installer's `--install-*-service` tasks) runs setup when the service is older, instead of reusing it.
- The restart after an in-app update runs that same path for each enabled service. This is the only automatic prompt: an ordinary startup never asks for elevation, so declining doesn't bring a prompt back at every sign-in.
- Declining or failing that setup falls back to the normal restore, so monitoring continues with the older service. Settings → Services shows Repair for a working service that is older than the app, and Repair updates it.

## What landed

`ProtectedServiceEndpoint.IsInstalledOlderThan`, `ServiceOutdated` on both setup brokers, `ServiceUpdateAvailable` and the outdated check in `CpuTemperatureClient` and `NetworkMonitoringController`, the post-update trigger in `MainWindow.CpuTemperatureMonitoring.cs` and `MainWindow.NetworkMonitoring.cs`, and Repair visibility in `SettingsWindow`. Repair keeps its existing label rather than adding an "Update" string. Unit tests cover the version comparison and the reuse-versus-replace behaviour of both controllers.

Departures and limits:

- Originally, each service's signed helper requested approval separately. [The shared update coordinator](SERVICE-UPDATE-APPROVAL.md) now combines required service updates under one approval while preserving separate transactions.
- Updates from the standalone installer or WinGet aren't followed by an automatic service update. Those services update on Repair or the next in-app update.
- UAC, SCM replacement and the post-update restart were not exercised on a real machine. Tests use fake setup and connections.

## Per-service minimums for automatic upgrades

The restart after an in-app update now compares each enabled service to its own minimum installed version. The initial network minimum is 5.1.0, a release with the current network collector. The sensor minimum is 5.2.1, which shipped expanded hardware readings including CPU package power. A service at or above its minimum reconnects through the normal startup path. Both services now share one minimum, 7.0.0, the first release in which one Windows account cannot use up every service connection.

Carry the minimums forward for app-only releases. Raise the affected broker's `MinimumInstalledVersion` to the first release containing a service change that existing installations should receive. This includes capability, correctness and security fixes in the service or its bundled dependencies.

The release still builds and signs both service bundles with the app version. Settings Repair, explicit enable and the installer service tasks still use the bundled release version and their existing setup and recovery paths.
