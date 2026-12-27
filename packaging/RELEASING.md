# Releasing WinMon

The scripts require Windows x64, PowerShell 7.4 or later, the .NET SDK pinned in `global.json`, Inno Setup 6.7.3, and a NativeAOT-capable Visual Studio Desktop C++ workload with the Windows SDK. Official release packaging signs and timestamps the application, service, setup helper and installer through Azure Artifact Signing. Its pinned PowerShell module also requires the .NET 8 runtime. Inno Setup's commercial licensing guidance applies to use of its compiler; see its [license information](https://jrsoftware.org/isorder.php).

## Code signing policy

See the [Code signing policy](../docs/CODE_SIGNING.md) for Azure OIDC, signing permissions, and the `release` environment secrets. Include a policy link and an accurate signing-status statement in release notes. Authenticode and the RSA update-manifest signature are separate requirements; both must verify before publication.

## Build locally

From the repository root:

```powershell
./tools/Install-InnoSetup.ps1
./tools/New-Release.ps1 -ExpectedTag v4.0.1 -CodeSign -UpdateSigningKeyPath C:\secure\winmon-update-private.pem
```

The compiler bootstrap downloads the pinned vendor release, verifies its SHA-256 and Authenticode signature, and installs it per-user under `artifacts/toolchain`. It also registers the compiler's own uninstaller with Windows. An existing compiler can instead be supplied with `-InnoCompiler path/to/ISCC.exe`; use version 6.7.3.

The release script checks the product/application manifest versions, runs the complete Release test suite, publishes the self-contained Windows x64 desktop, CLI and MCP executables into isolated build output, signs all three for official releases, compiles all three installers, and generates:

- `WinMon-<version>-win-x64.zip`: desktop executable, signed CLI/MCP companions for legacy updaters, MIT license, portable instructions and `portable.flag`. Extract into a writable folder; preserve `settings.json` when upgrading.
- `WinMon-Cli-<version>-win-x64.zip`: `WinMon.Cli.exe`, MIT license and terminal instructions. It has no desktop settings or updater.
- `WinMon-<version>-Setup-x64.exe`: per-user desktop installer targeting `%LOCALAPPDATA%\Programs\WinMon`. It adds a Start menu entry, optional desktop shortcut and desktop Apps & Features entry. Existing bundled tools are refreshed for legacy updater validation; fresh desktop installs omit tools. Close WinMon and bundled tool sessions before upgrading; silent installations do not launch them.
- `WinMon-Cli-<version>-Setup-x64.exe`: independent per-user CLI installer targeting `%LOCALAPPDATA%\Programs\WinMon CLI`, with optional owned PATH integration and explicit legacy owned-PATH cleanup. CLI updates are manual.
- `WinMon-Mcp-<version>-Setup-x64.exe` and `WinMon-Mcp-<version>-win-x64.zip`: independent MCP installer and portable archive. The installer targets `%LOCALAPPDATA%\Programs\WinMon MCP` and offers unchecked registration with installed Codex and Claude Code clients. MCP updates are manual; the ZIP requires manual registration.
- Both MCP downloads include the plugin manifest, MCP configuration and performance-diagnostics skill under `claude-code-plugin` beside the server. Configure `WINMON_MCP_EXE`; see [MCP setup](../docs/MCP.md). Bundling the plugin does not enable it or register agent clients automatically.
- `WinMon-<version>-winget.zip`: desktop, CLI and MCP WinGet schema 1.12.0 manifests under the community repository's directory structure. Installer hashes are calculated from the final signed installers. The CLI manifest selects its user PATH task for silent installs; the MCP manifest deselects client registration tasks. This ZIP is retained in Actions artifacts for submission and excluded from GitHub release assets.
- `desktop-update-manifest.json` and `desktop-update-manifest.sig`: emitted only when `-UpdateSigningKeyPath` is supplied. The first is a compact signed record of the desktop portable ZIP and installer name, size and SHA-256; the second is its base64 RSA SHA-256 PKCS#1 v1.5 detached signature. `update-manifest.json` and `update-manifest.sig` are exact copies for legacy desktop discovery. Publish these aliases only alongside compatible companion payloads: the desktop ZIP includes the signed CLI/MCP executables and the installer refreshes existing bundled tools. Never add aliases to an older desktop-only release without rebuilding its payloads and signing their new hashes.
- `cli-update-manifest.json` / `.sig` and `mcp-update-manifest.json` / `.sig`: emitted with the same signing key for each tool's explicit `update check` / `update install` commands. Each manifest binds only that tool's installer and ZIP; unsigned local packages are not eligible. No tool polls for updates in the background.
- `SHA256SUMS.txt`: checksums for public release assets, excluding the Actions-only WinGet ZIP.

Assets are placed in `artifacts/releases/<version>`. Existing output is refused to prevent accidental replacement of a published version. For another local build, specify a fresh `-OutputDirectory`. Build output and TRX results remain under the printed `artifacts/packaging/<run>` directory. These are repeatable build steps, not a guarantee of byte-identical binaries.

The installer supports x64 Windows starting at build 14393; runtime compatibility does not establish Microsoft support for an out-of-support Windows edition. Windows ARM64 and x86 are not included in this release. No separate .NET installation is required.

## Optional service payload

Signed desktop releases first run `tools/New-NetworkServicePackage.ps1`: publish the self-contained service and NativeAOT helper, sign both through Artifact Signing, and sign a bounded version/runtime/protocol/hash/size manifest with the existing RSA release key. The four assets are embedded into both the desktop and CLI executables before they are signed. Desktop portable updates replace desktop alone and retain its original until startup succeeds; CLI/MCP updates are manual. Legacy companion journals retain recovery support; see [migration](../docs/INSTALLER-MIGRATION.md). `-CodeSign` requires the matching RSA private key. Unsigned local builds omit the bundle and cannot provision a service. Neither path installs a service during packaging. Signed installers expose an unchecked `networkservice` task that runs `WinMon.exe --install-network-service` as the original installer user after file installation and enables that user's monitoring preference only on success. The task is not preselected again on upgrades. Unsigned installers omit it. Cancellation or failure leaves WinMon installed and reports that Settings → Network can retry; silent installers log the failure without a dialog. The service retains its independent removal lifecycle. A signed/protected installation acceptance run remains mandatory before release; unit tests and fake signing-boundary tests do not establish UAC, SCM or alternate-account behavior. Microsoft Store builds reject a supplied network setup bundle.

CPU sensor service bundles follow the same release trust model. `New-SensorServicePackage.ps1` publishes and signs `WinMon.SensorService.exe` and the NativeAOT `WinMon.SensorSetup.exe`, then signs `sensor-service.zip` metadata with the existing release key. `New-Release.ps1 -CodeSign` embeds its four assets into the desktop via `SensorServiceBundleDirectory`; it does not add them to CLI/MCP or Store. The payload includes the pinned library/module license texts and notices. Packaging installs no service. Signed desktop installers also expose an unchecked `sensorservice` task: install official PawnIO silently if missing, then run `WinMon.exe --install-sensor-service` as the original installer user and save the enabled preference only on success. Both setup steps can request administrator approval. `packaging/PawnIO.json` pins the official installer URL/version/SHA-256; `Get-PawnIoInstaller.ps1` verifies it during signed packaging, and the installer checks again before execution. The signed sensor helper embeds the verified PawnIO installer and its pin before Authenticode signing. The signed desktop and portable packages carry that helper. Inno also embeds the installer for the optional hardware sensor task so Inno can coordinate restarts. Exit 3010 requests a restart; missing registration or any failed/declined setup leaves WinMon installed and directs users to Settings → Services. The task is not selected on upgrades. Settings Save or Repair can install PawnIO offline under the sensor helper’s UAC approval. Exit 3010 tells Settings to ask the user to restart and retry, and leaves new sensor enablement unsaved. Removal preserves PawnIO and network monitoring. Run `tools/Test-InstallerServices.ps1` and `tools/Test-ReleaseSigning.ps1` for compilation, simulated sequencing and release trust gates. A signed clean-machine install/repair/rollback/removal acceptance run and physical AMD/Intel sensor validation remain required before claiming that native path verified.

The manual `network-service-validation.yml` workflow builds both signed service bundles and uploads private workflow artifacts and test evidence without publishing a release or installing a service. It requires the existing release environment and signing identities. Version 4.4.0 CPU service install/repair/removal passed in the development VM using [run 45857919556](https://github.com/galenblakeman/WinMon/actions/runs/45857919556); that run does not establish clean-machine, alternate-account, rollback/reboot or physical sensor acceptance. Both helpers require the Desktop C++ workload and Windows SDK for NativeAOT publishing. Shared setup waits for the stopped service process to exit before replacing or retiring its files.

## MSIX / Microsoft Store

Build the additional Store channel with `tools/New-MsixPackage.ps1`. See [MSIX packaging and validation](msix/README.md) for identity inputs, prerequisites, local testing and submission. Store builds disable the GitHub updater; installer and portable builds retain it.

## Validate the installer

Use a clean Windows user profile or disposable VM/CI runner:

```powershell
./tools/Test-Installer.ps1 -InstallerPath ./artifacts/releases/4.0.1/WinMon-4.0.1-Setup-x64.exe
```

This refuses to run if a WinMon installer registration, startup entry or app shortcut already exists. It checks the running-app mutex, silent installation, uninstall metadata, shortcut target, the installed executable's native smoke run, same-version repair, portable preference preservation, and cleanup of app-owned startup/hotkey integration. Independent CLI/MCP lifecycle acceptance checks their own install, repair and uninstall; MCP protocol checks use `Test-McpStdio.ps1`. Run these in a clean profile, preserving the host's existing client configurations. The MCP check requires PowerShell 7.4 but no SDK or agent client. Logs and smoke evidence remain under `artifacts/installer-validation`. This repair test does not replace a real older-to-newer version upgrade test before subsequent releases.

Uninstall preserves preferences. It removes the startup registry value, the app's optional root-level launch-hotkey shortcut, and an installer-owned PATH entry only when they target the executable or installation being uninstalled. The installer's `Programs\WinMon\WinMon.lnk` is separate from the app-managed `Programs\WinMon.lnk`, so installing does not turn on launch hotkeys.

Signed desktop uninstall also offers service removal, checked by default, before removing desktop files. Network, hardware sensor and background collection removal share one UAC approval. Background history deletion is a separate unchecked choice; PawnIO and per-user preferences/session history remain. Declining approval or a partial failure still allows desktop uninstall and reports the affected components. Silent uninstall defaults to service removal with history retained; `/KEEPSERVICES` skips it and takes precedence over `/DELETEBACKGROUNDHISTORY`, which explicitly clears background history with removal. Unsigned installers omit service cleanup. `tools/Test-ServiceUninstall.ps1` checks the actual Pascal options, dispatch and reporting with a stub executable boundary; `-PreviewOptions` builds an isolated visual preview that exits before installation. Signed native acceptance must cover one approval, cancellation, alternate administrator credentials, all-user effects, partial failures and history retention/deletion. See [the design](../docs/design/SERVICE-UNINSTALL.md).

The release workflow also extracts the desktop archive and runs `Test-InstallerMigration.ps1 -PublishDirectory <extracted folder>`. This compiles a unique disposable installer without shortcuts or app launch, checks fresh-install companion exclusion and existing bundled-companion replacement, verifies legacy desktop PATH cleanup preserves standalone CLI ownership, and restores the original user environment. Installer identity and ownership records are isolated from the real installation. This regression fixture does not replace an actual historical bundled-installer upgrade/uninstall test.

## GitHub Releases

The `Package release` workflow can be run manually to build and validate artifacts without creating a release. Pushing a `v<version>` tag runs the same checks and creates a **draft** GitHub release with the assets and generated release notes. The tag must match `Directory.Build.props` and `app.manifest`. Every run requires the Azure OIDC secrets and `WINMON_UPDATE_SIGNING_KEY_BASE64` in the `release` environment and produces Authenticode-signed artifacts plus a signed update manifest. The workflow uses the SDK from `global.json`, the pinned compiler, and WinGet 1.29.380 on Windows Server 2025. It requires GitHub Actions and a `GITHUB_TOKEN` allowed to write repository contents. Before a signed run, verify the environment restrictions, deployment approval, secret placement, protected `v*` tags and reviewed default branch in [code signing](../docs/CODE_SIGNING.md#github-configuration). See [update publishing](../docs/UPDATING.md) for key provisioning and rotation.

Signed release assets are uploaded as `winmon-signed-release` before installer acceptance starts. Desktop, CLI, MCP and migration validation run as separate steps with six-minute limits, so a stalled check is identified without losing the signed packages. Publication still requires all validation steps to pass.

The signed desktop check selects the Background collection installer task on a disposable runner. It verifies service startup and archive creation, removes the collector’s Performance Monitor Users membership to exercise repair, and verifies that uninstall removes the collector, its group membership and the archive.

GitHub releases contain 15 uploaded assets. The workflow prepends the versioned desktop/CLI/MCP download table from `packaging/RELEASE-NOTES.md` to generated release notes. WinGet material remains in Actions artifacts; no standalone plugin ZIP is published. All updater metadata, legacy aliases and application download filenames are preserved. Run `tools/Test-ReleaseSigning.ps1` to check packaging, public asset selection and download links without publishing or contacting Azure.

For each release:

1. Set `Version` in `Directory.Build.props` and its matching four-part `assemblyIdentity version` in `src/WinMon/app.manifest`. Update the README version. If the release includes a service change that existing installations should receive, raise that service's [automatic upgrade minimum](../docs/design/SERVICE-UPDATES.md#per-service-minimums-for-automatic-upgrades).
   Also set the ResourceMon version, SHA-256 and size in `src/WinMon/Updates/ResourceMonBridge.cs` to its current release.
2. Review and commit the intended source and packaging changes. Test the installation and upgrade on the supported Windows versions you intend to advertise.
3. Create and push the matching tag (for example `v4.0.1`). This is a separate publishing action; the local scripts never commit, tag or push.
4. Review the workflow results, draft release notes, assets, checksums and signing status. Publish the draft when ready.

Once a release is public, keep its assets unchanged: WinGet URLs and hashes refer to those exact bytes. Ship corrections under a new version. If adding signatures later, sign the application before packaging and the installer before generating WinGet manifests/checksums.

## Service validation before release

For service-only native acceptance before a release, the manual `Build signed network service test bundle` workflow builds and signs the helper/service with the existing release environment and uploads Actions artifacts. It creates no release or tag and installs nothing. The isolated validation branch bootstrapped this workflow with a branch-restricted push trigger; run 42426234294 built and signed the bundle successfully, and local package verification passed. Native installation acceptance remains separate. Use an approved reviewed ref and verify the downloaded bundle before installing it. See [code signing](../docs/CODE_SIGNING.md#service-validation-without-a-release). Unsigned local packages omit provisioning and cannot validate the first-enable installation path.

## WinGet submission

Before the first automated submission, keep the `galenblakeman/winget-pkgs` fork available. Create a classic personal access token for the `galenblakeman` account with only the `public_repo` scope, an expiration, and no additional scopes. That scope is required to push branches to the public fork and open pull requests against `microsoft/winget-pkgs`, but it also grants write access to the account's other public repositories. In the WinMon repository, open **Settings → Environments → release → Environment secrets**, add it as `WINGET_TOKEN`, and retain the existing trusted-branch/tag and reviewer protections. Do not add it as a repository or organization secret. The workflow checks out the trusted default branch without persisting `GITHUB_TOKEN` credentials, and only the submission step receives the PAT. The token owner must complete Microsoft's CLA if GitHub requests it on the first PR.

Publish the stable draft from the GitHub UI while the successful tag build's artifact is retained. The publication run of **Package release** checks each installer URL and SHA-256 against GitHub's release metadata, then opens separate desktop, CLI and MCP PRs. Drafts, prereleases and manual builds do not submit. The Actions job summary links each PR and reports Microsoft validation for up to ten minutes. A pending result is a warning. Inspect the linked PR for later feedback and moderator approval.

Rerun the publication job to recheck status or retry a partial submission. It retries transient GitHub failures and rate limits, reuses matching PRs, recovers branch or PR creation whose response was interrupted, and skips versions already in the catalog. Resolve closed or failed submissions on the linked PR. If a fork branch differs from the expected submission, inspect it manually; delete that version-specific branch only after confirming it contains no work that should be retained, then rerun the job. The workflow never updates or force-pushes an existing branch.

### Manual fallback

Generating manifests does not publish a package to WinGet. First publish the GitHub release so the versioned installer URL is publicly downloadable. Download the `winmon-signed-release` Actions artifact from the matching workflow run (or use local release output), extract `WinMon-<version>-winget.zip`, and validate its version directory:

```powershell
winget validate --manifest ./manifests/g/GalenBlakeman/WinMon/4.0.1
winget validate --manifest ./manifests/g/GalenBlakeman/WinMon/Cli/4.0.1
winget validate --manifest ./manifests/g/GalenBlakeman/WinMon/Mcp/4.0.1
```

Copy each package directory into a fork of [`microsoft/winget-pkgs`](https://github.com/microsoft/winget-pkgs) and submit a separate pull request per package. Follow Microsoft's [submission instructions](https://learn.microsoft.com/windows/package-manager/package/repository) and [validation requirements](https://learn.microsoft.com/windows/package-manager/package/winget-validation). Local schema validation does not prove acceptance or a working public download URL. Recheck each downloaded release asset's SHA-256 before submission.

After Microsoft accepts the package, users can install and upgrade it with:

```powershell
winget install --id GalenBlakeman.WinMon --exact --source winget
winget upgrade --id GalenBlakeman.WinMon --exact --source winget
winget install --id GalenBlakeman.WinMon.Cli --exact --source winget
winget upgrade --id GalenBlakeman.WinMon.Cli --exact --source winget
winget install --id GalenBlakeman.WinMon.Mcp --exact --source winget
winget upgrade --id GalenBlakeman.WinMon.Mcp --exact --source winget
```

Each new stable version goes through the same publication and submission process. Microsoft controls catalog acceptance and publication.
