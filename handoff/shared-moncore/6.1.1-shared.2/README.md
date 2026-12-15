# MonCore shared baseline handoff

All four archives target `net10.0`. Internal dependency brackets in the table specify exact versions. The external values are the NuGet lower bounds recorded in the nuspecs. Consumer lock files record the resolved graph.

- Source repository [galenblakeman/WinMon](https://github.com/galenblakeman/WinMon), branch `codex/shared-moncore-baseline`, package source commit `37d859f77c6311060f4e56adca882ec7a80b1cb9`.
- Artifact commit `d529177fa9b3d9d2ba5fac3f71a890545bfadaba`, directory `handoff/shared-moncore/6.1.1-shared.2`. The archives and machine-readable manifest are available at that commit. [Canonical artifacts](https://github.com/galenblakeman/WinMon/tree/d529177fa9b3d9d2ba5fac3f71a890545bfadaba/handoff/shared-moncore/6.1.1-shared.2)
- MacMon migration `03f15ecec69a4c3d74f4572357c1bb959eb55c40` and LnxMon migration `9e0e71cb4c5e6398e912c9b6cb9f655779e4a23d` are on their respective `codex/shared-moncore-baseline` branches. [MacMon commit](https://github.com/galenblakeman/MacMon/commit/03f15ecec69a4c3d74f4572357c1bb959eb55c40) · [LnxMon commit](https://github.com/galenblakeman/LnxMon/commit/9e0e71cb4c5e6398e912c9b6cb9f655779e4a23d)

| Package | Version | NuGet dependencies | SHA-256 | NuGet content hash (Base64 SHA-512) |
| --- | --- | --- | --- | --- |
| MonCore | `6.1.1-shared.2` | None | `569f6580af69c21dca4bb5c3bc3da212c8777d39d3bf6c9ff26ad6f1e74e5623` | `p2Teo8VefcmEGvkw0eNrFx/6iPLwyFTFoIexHmPKQuRMqxUK/r+ELgbApBc3OfUlTFsBEZAMYSGbqDn1qOrChA==` |
| MonCore.Headless | `6.1.1-shared.2` | `MonCore [6.1.1-shared.2]` | `c7ddd5a4cb6e9f4bd6768ed4d98f7b70c0a8d3479699fcccec8986985a0e3164` | `oqiJn0geoKxydWxcXGBkeN5awDCFZITQMzcFugx9Xop5/2M++Pg6BfJn6pVa8eHICwEFIFxr96dMxH4CX3a+5g==` |
| MonCore.Terminal | `6.1.1-shared.2` | `MonCore.Headless [6.1.1-shared.2]`, `Spectre.Console 0.57.2`, `System.CommandLine 2.0.15` | `12b609482e119fc5baec5e8bcc40570e1baa4276c1c50010490e2073ad995029` | `OXKBd1LhhR2IoAJAtIT+9hveJLNjRIZQuArECAPjnR3d/Qi3UZBx1bqPxMNLcvS2zeQxPq60mU1Yd6y2e9CA7Q==` |
| MonCore.Mcp | `6.1.1-shared.2` | `ModelContextProtocol 2.4.0`, `MonCore.Headless [6.1.1-shared.2]` | `b7ef7556c478fe99264e86e37fcf8af24c47b3859caffd5234d0a622295e66f8` | `O2Xgnoa3dC4xbDouDTZuB5YJgvjgtLcXi01Oh/JxnHeLzA2JBHMIalkGtnODLmeEbBaqntfpFT11MynNysYnrA==` |

## Retrieve the original archives

```sh
git clone --single-branch --branch codex/shared-moncore-baseline https://github.com/galenblakeman/WinMon.git winmon-shared
git -C winmon-shared switch --detach d529177fa9b3d9d2ba5fac3f71a890545bfadaba
feed="$PWD/winmon-shared/handoff/shared-moncore/6.1.1-shared.2"
```

Transfer the four archives and [shared-packages.json](shared-packages.json) together when copying offline. Verify the SHA-256 values against the table or manifest. NuGet enforces the Base64 content hashes through locked restores. The canonical bytes were built on Windows. Cross-platform builds can produce different archives for identical source. The archived identities designate these exact bytes.

## SDK and tools

- Canonical build on Windows x64, NT build 26300, .NET SDK `10.0.405`, MSBuild `18.9.25.57119`, PowerShell `7.7.0`, Git `2.56.1.windows.2`.
- NuGet `7.9.1-rc.57119+13555f31c663b9fca05fc48a172e8be68c334d5c.13555f31c663b9fca05fc48a172e8be68c334d5c`.
- WinMon requests SDK `10.0.405`, MacMon `10.0.401`, LnxMon `10.0.402`. The consumer pins allow latest patch in their feature band. This handoff was tested with `10.0.405` on Windows and Ubuntu 22.04 WSL2. MacMon archive staging was tested using Python `3.12.10`.
- Consumer UI dependencies remained at Avalonia `12.1.4`. MacMon also pins SkiaSharp `4.150.1` and Microsoft.Extensions.Hosting `10.0.15`. The synchronization leaves product versions at WinMon 6.1.1, MacMon 6.0.6 and LnxMon 6.1.2.

## API and archives

- Compared with WinMon main `25766fc1`, the synchronization changes package metadata and dependency resolution. The four libraries contain the existing runtime code. A focused package comparison covers the older LnxMon pin below.
- Compared with the MacMon core pin `131ffc211f2faa59b5c5e8a7e413bf3d4944efae`, `ServiceCatalog.MonotonicTimestamp` is additive and supports service-host attribution across wall-clock changes. Host library runtime source matches the old `6fec2a16deefb0e7e72975e7cfac23d3e7035158` pin. The canonical host packages require the matching Headless and core versions.
- Compared with LnxMon's older package, whose nuspec points to `a7310243843cfda59e19a331a1ce2619021f103c`, the baseline includes exact-path capture handling, source-owned traffic correlation with process-lifetime and executable identity, coverage and unavailable-value metadata, and bounded recent-resource history and checkpoints. The investigation reader accepts format 1 and format 2 and writes bounded compact format 2. Existing platform-specific archive stores stay in their respective apps. Preserve ordinal Unix paths and pass `ProcessIdentityPolicy.ExactPaths` when constructing Unix monitoring and usage paths.
- MonitorSession continues to own sampling, cancellation, disposal and retention. The terminal and MCP libraries retain the shared presentation helpers and response budgets. Native collectors, system service integration, update code, localization and desktop UI remain platform-owned.

## Consumer migration

**MacMon.** Use the migration commit or refresh all four package references together from the manifest. Run the following from MacMon on macOS. Bootstrap uses the pinned WinMon artifact commit and verifies both hashes for all four packages before staging. For offline transfer use `bash tools/bootstrap-shared.sh "$feed"` instead of the first line.

```sh
bash tools/bootstrap-shared.sh
dotnet restore MacMon.slnx --locked-mode
bash tools/verify.sh --smoke
```

For a future intentional update, refresh the provenance manifest and exact references, run `dotnet restore MacMon.slnx --force-evaluate`, then validate a locked restore. The preceding MacMon manifest and hashes are preserved in its history at `45a4352`.

**LnxMon.** The migration commit vendors the canonical core archive in `dependencies/packages` alongside the previous immutable archive. The Linux CLI and MCP keep their existing native host implementations and consume core transitively. The normal and linux-x64/linux-arm64 release locks have been refreshed. Use these checks from the migration commit.

```sh
dotnet restore LnxMon.slnx --locked-mode -m:1
dotnet build LnxMon.slnx -c Release --no-restore -m:1 -p:UseSharedCompilation=false
dotnet test tests/MonCore.Linux.Tests/MonCore.Linux.Tests.csproj -c Release --no-build --no-restore
for host in LnxMon LnxMon.Cli LnxMon.Mcp; do
  dotnet restore "src/$host/$host.csproj" --locked-mode -p:LnxMonReleaseBuild=true -p:SelfContained=true
done
```

## Verification

- On Windows and Ubuntu WSL2, the focused portable suites passed 1,527 MonCore and 39 Headless tests per platform. They exercise portable identity, retention, archive and MCP response behavior.
- The original WinMon command was `./tools/Verify.ps1 -Smoke feature,usage,connections,capture,services`. Solution and benchmark builds succeeded. Eleven test projects passed. The final `WinMon.Tests` test host was stopped after nearly four minutes, with 3,764 tests reported passed before abort and 10,795 total tests executed across the run. Feature, Usage, Connections and Services smoke passed with 148, 15, 23 and 22 PNGs. Capture reached its 90-second cancellation deadline during settings rendering. The initial overall result was 18 steps passed and 2 failed. The desktop retry completed all 6,213 tests without failures.
- Final WinMon verification `./tools/Verify.ps1 -Smoke capture` exited successfully. All 12 test projects passed with 13,244 passes, zero failures, 61 expected not-executed cases and zero unexpected results. Capture passed and generated 96 PNGs. The final run had 16 passing steps and zero failed steps. Representative History export, Usage, Connections, Capture settings and Services renders from the two runs were visually inspected.
- MacMon passed the macOS RID locked restore on Windows, the Windows managed Release build, five bootstrap tests, remote and WSL offline archive staging, shell syntax checks and the byte-level check of all four archives and 16 copied DLLs. Its Windows host suite gave 288 passes, 22 failures and 3 skips with both the old and new pins. The WSL run gave 307 passes, 3 failures and 3 skips. All three WSL failures also reproduce with the old pins. The Windows collector suite gave 1,033 passes, 83 failures and 31 skips, including Darwin and native-library requirements. Run `bash tools/verify.sh --smoke` on macOS for native collectors, launchd, UI, CLI and MCP acceptance.
- The Linux exact-path capture benchmark measured 3.774 µs and 896 allocated bytes per observation with each package, using a synthetic 850-process fixture. [Harness](CapturePerf.cs) · [Raw batches](linux-capture-performance.json)
- LnxMon passed the Ubuntu WSL2 Release build, 363 Linux tests, normal and release locked restores, hash checks across 9 locks and 4 copied DLLs, CLI and MCP version checks, a live JSON snapshot, and an MCP initialize and tools/list exchange returning 26 descriptors. The WSLg desktop stayed open in a 12-second startup smoke after adding temporary `libICE` and `libSM` libraries to that process. Full native Linux UI interaction and release-package smokes remain acceptance work.
- An initial local `6.1.1-shared.1` core candidate was created before the original pack command failed during restore. The complete archives use the fresh `6.1.1-shared.2` identity. Existing package archives and recorded hashes were preserved. The three synchronization branches were transferred to GitHub without publishing a product or NuGet release.
