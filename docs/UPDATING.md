# Updating WinMon

WinMon desktop checks the public GitHub Releases feed after startup and periodically while it runs when automatic update checks are enabled. A release becomes eligible only when it contains `desktop-update-manifest.json` and `desktop-update-manifest.sig`. WinMon verifies the RSA SHA-256 PKCS#1 v1.5 signature with the public key compiled into the app, then verifies the selected download's file name, size and SHA-256 against that signed manifest. Drafts, prereleases, malformed releases and unsigned manifests are rejected or ignored.

Selecting **Update Now** first checks GitHub again, so it installs the newest release rather than the one the footer first offered; an unchanged release costs one `304 Not Modified` response, and if that check fails the offer already verified is used. It downloads to `%LOCALAPPDATA%\WinMon\Updates`, preserves settings, exits normally, and starts the updater. Portable updates replace desktop alone and retain its original until desktop startup succeeds, restoring it on failure. Installed updates run the per-user desktop installer and validate desktop's executable version. New portable transactions leave CLI, MCP, `portable.flag`, settings, the license and other files untouched. Installed updates also refresh existing bundled CLI/MCP copies for legacy compatibility. Legacy journal recovery still handles older companion backups.

Signed release packaging also emits byte-identical `update-manifest.json` and `.sig` aliases for legacy bundled desktops. The desktop ZIP includes signed CLI/MCP companions because old portable helpers extract and validate them. The desktop installer refreshes existing bundled companions because old installed helpers validate their versions after setup; it does not install tools into a fresh desktop directory. Close bundled tool sessions before upgrading. Current portable desktop updaters still replace only desktop, and independent tool installations remain separate. Releases without the aliases require manual upgrade; see [migration instructions](INSTALLER-MIGRATION.md).

CLI and MCP use explicit terminal commands: `WinMon.Cli update check|install` and `WinMon.Mcp.exe update check|install`. Their releases carry `cli-update-manifest.json` / `.sig` and `mcp-update-manifest.json` / `.sig`, signed by the same trusted key. Installed copies launch their own verified installer; portable copies download a verified product ZIP for manual extraction. There are no automatic/background checks or new agent-facing MCP tools. A successful installer launch reports that setup started, not that the installation already completed; restart tool/client sessions after setup completes.

When no newer WinMon exists, the footer offers ResourceMon, WinMon's successor. **Update now** then downloads a ResourceMon installer whose size and SHA-256 are compiled into WinMon, waits for the user to finish it, and removes WinMon. See [Moving to ResourceMon](design/RESOURCEMON-BRIDGE.md).

## Publishing an eligible release

The update signing key is distinct from Authenticode code signing. Keep the RSA private key outside the repository. Provision the matching public key once, review and commit it in the application before issuing an update-enabled release.

### One-time key setup

Use PowerShell 7.4 or later. Generate a permanent RSA key pair in a private folder outside the checkout; run this once and retain a secure backup of the private key:

```powershell
$signingDirectory = Join-Path $env:USERPROFILE '.winmon-signing'
New-Item -ItemType Directory -Path $signingDirectory -ErrorAction Stop | Out-Null
$signingKey = [Security.Cryptography.RSA]::Create(3072)
try {
    $privatePem = $signingKey.ExportPkcs8PrivateKeyPem()
    [IO.File]::WriteAllText((Join-Path $signingDirectory 'winmon.update-private.pem'), $privatePem)
    [IO.File]::WriteAllText((Join-Path $signingDirectory 'winmon.update-public.pem'), $signingKey.ExportSubjectPublicKeyInfoPem())
    [IO.File]::WriteAllText((Join-Path $signingDirectory 'github-secret.txt'), [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($privatePem)))
}
finally { $signingKey.Dispose() }
```

The script refuses an existing folder to avoid overwriting a signing identity. `github-secret.txt` contains private key material too. In **GitHub Settings → Environments → release → Environment secrets**, create **WINMON_UPDATE_SIGNING_KEY_BASE64** using that file's entire content. Keep both private files out of Git and release uploads. Then provision the public key from the repository root:

```powershell
./tools/Set-UpdatePublicKey.ps1 -PublicKeyPath (Join-Path $env:USERPROFILE '.winmon-signing/winmon.update-public.pem')
```

Review and commit **only** `src/WinMon/Updates/update-public-key.pem` with the updater code. This initial updater-enabled build must be distributed manually to copies that do not yet have the updater or its trust key. Subsequent signed releases can be offered through the footer. Authenticode signing is configured separately through [Azure Artifact Signing](CODE_SIGNING.md).

### Building a release

```powershell
./tools/New-Release.ps1 -UpdateSigningKeyPath (Join-Path $env:USERPROFILE '.winmon-signing/winmon.update-private.pem')
```

`Set-UpdatePublicKey.ps1` accepts an RSA PEM public key of at least 2048 bits and writes the canonical SubjectPublicKeyInfo PEM file at `src/WinMon/Updates/update-public-key.pem`. That file is intentionally committed: it is public trust material compiled into the app, never a secret. A release can only be verified by apps already carrying its public key. Key rotation therefore needs a bridge release signed by the old key that carries the new key and understands both keys; do not replace the key in an update-enabled release without that bridge.

`New-Release.ps1 -UpdateSigningKeyPath C:\secure\winmon-update-private.pem` first requires that the private RSA key (at least 2048 bits) matches the committed `update-public-key.pem`; it then emits `desktop-update-manifest.json` and its base64 detached `desktop-update-manifest.sig`. The manifest contains only the exact versioned x64 portable ZIP and installer names, each no larger than 512 MiB. Without that parameter the package is intentionally marked in the build log as ineligible for in-app updating; this is suitable for local testing only.

Every GitHub Actions release-packaging run, including manual validation runs, requires the `release` environment secret `WINMON_UPDATE_SIGNING_KEY_BASE64` containing the base64-encoded PKCS#8 RSA private-key PEM. The workflow writes it to the runner's temporary directory only, passes it to the packaging script, and fails if the secret is absent. Do not put the private key in workflow files, release assets or secrets with a broader scope than the release workflow.

WinMon 1.0.3 is the first release configured with the permanent update trust key. Install it manually on older copies that do not carry that public key. Back up the corresponding private key securely: losing it prevents issuing updates trusted by those installations. Never replace it without the bridge-release rotation described above.

## Recovery and verification

The helper waits for the original process to commit and exit, however long its shutdown takes (a service restart in progress delays it), and blocks competing normal launches while applying an update. Preferences are saved before shutdown is committed. The restarted app must produce a valid monitoring sample within 60 seconds. On a machine whose CPU Windows cannot report, such as one with more than one processor group, a sample with the other resources counts. A failed portable startup restores the backup and relaunches the previous executable. Installed updates retain the installer's error log and restart the executable left by Setup; they do not promise automatic installer rollback. If that restarted executable is still running when the 60 seconds end, it is left running rather than started again. Windows itself is never restarted by the updater.

Transactions and error logs remain under `%LOCALAPPDATA%\WinMon\Updates`. After an interrupted portable replacement, launching a healthy replacement completes its pending journal; if the helper is still running, it owns readiness and rollback. Large successful downloads/backups are cleaned up after success or on a later launch. A power failure that leaves an executable unable to start may require manually restoring the `.WinMon-<token>.backup.exe` from the application directory or reinstalling. Recovery cannot run when no executable can start.

The optional per-process network service is maintained separately from the app. Signed desktop executables carry a verified setup bundle, but ordinary startup and app updating do not silently install or replace the service. A compatible authorized service is reused; an incompatible protocol shows **Network service update required**. Explicit enable/repair in Settings can request elevation to update the protected service. Disabling monitoring or uninstalling a per-user app leaves the shared service installed; remove it explicitly through Settings or its Windows Installed apps entry. Signed bundle publishing and local verification have passed; installed-service update/rollback acceptance remains pending in the [feature checklist](design/PER-PROCESS-NETWORK-IMPLEMENTATION.md).

Run the isolated end-to-end harness from PowerShell 7.4+ on Windows:

```powershell
./tools/Test-Updater.ps1 -IncludeRollback -IncludeInstaller
```

It refuses existing WinMon processes/installations, publishes fixtures with temporary keys, checks cancellation and signature tampering, performs a real portable replacement/restart, verifies failed-startup rollback, and upgrades/uninstalls an isolated per-user installer fixture. It preserves JSON evidence under `artifacts/updater-validation` and removes its temporary private key. It exercises local assets and helper processes; it does not publish or validate a live GitHub release.
