# Shared MonCore package baseline

WinMon owns four portable .NET 10 libraries. Windows references the projects directly. The canonical packages use a common version from `src/SharedMonCore.Pack.props` and exact internal NuGet dependencies. The platform projects own their native collectors, services, updates, localization and interfaces.

From a clean committed WinMon checkout with the SDK in `global.json`, run `./tools/New-SharedMonCorePackages.ps1 -OutputDirectory <new-directory>`. The script assembles the set in dependency order and records the source commit, package dependency ranges, SHA-256 and NuGet content hashes. Transfer the emitted archives with that manifest. Each published identity designates one recorded archive. Assign a fresh version before distributing a changed build.

## Source comparison

The macOS consumer's core `6.0.3-macos.4` came from `131ffc211f2faa59b5c5e8a7e413bf3d4944efae`. Its three `0.1.0-preview.4-macos.8` hosts came from `6fec2a16deefb0e7e72975e7cfac23d3e7035158`. Against WinMon `25766fc1`, the host sources match and core adds monotonic clock bracketing for service-host lifetime attribution. The native SCM adapter remains in MonCore.Windows.

The Linux consumer's vendored `6.0.2-macos.1` nuspec points to `a7310243843cfda59e19a331a1ce2619021f103c`. Its archive SHA-256 is `dc5f7a8bda37d0e11172ed96ca99adf29172aee8ffac5df1411a0ba2cb116437`. The current baseline carries the portable changes from [the earlier reconciliation](PORTABLE-MONCORE-RECONCILIATION.md) and the later recent-resource history and checkpoint changes.

The macOS consumer's historical process-identity and network-identity patch series was retired after upstream integration and macOS validation. Current core retains ordinal Unix executable paths, process lifetime and exec-segment attribution, source-owned traffic, coverage and unavailable-value semantics, bounded history and compact investigation archives with format 1 reads and format 2 writes. Headless still delegates sampling to MonitorSession. The host libraries retain terminal rendering and MCP response budgets.

## Landed

The package set uses the existing portable implementations. The source changes configure packaging and provenance. The macOS consumer can refresh all four pins together. The Linux consumer uses MonCore directly and retains its native hosts. The canonical artifact manifest records the versions, hashes and exact dependencies used for both migrations.

The [6.1.1-shared.2 handoff](../../handoff/shared-moncore/6.1.1-shared.2/README.md) records the canonical archives, consumer commits and acceptance results.
