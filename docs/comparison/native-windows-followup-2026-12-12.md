# WinMon parity follow-up — December 12, 2026

Starting checkout: `D:\Projects\WinMon`, branch `main`, commit `7bf5b484`, version 6.0.3. The working tree was clean and local main was seven commits ahead of its existing origin/main reference. No release or publishing work was performed. Selected SDK: 10.0.405; SDK pin 10.0.402 with latest-patch roll-forward; desktop target .NET 10 WPF; NUnit 4.6.1, adapter 5.2.0, Microsoft.NET.Test.Sdk 18.12.0.

## Changes

| Original finding | Change | Acceptance status |
| --- | --- | --- |
| Detailed/saved History labels its frozen right edge “Now” | Use the existing fixed-end resource-chart path with the final observation as the end. Selection preserves the end; Refresh replaces it. Suppress the redundant marker timestamp on frozen History so it cannot overwrite clock-axis labels; the selected time remains below the chart. New regression covers initial view, earlier selection, reopened incident and refreshed history. | Passed final full verification and the new timeline regression. |
| History interpretation/device metrics are clipped | Wrap coverage, source and attribution. Place the attribution/event explanation in one bounded scroll area and selected-moment readings in a proportionally sized scroll area. Keep space for the contributor list at minimum size. | Passed covering smoke checks; final captures inspected below. |
| Sorted Threads header nearly touches I/O | Inset the I/O header and I/O cells by 8 DIPs, preserving the existing column widths, process-name space and numeric alignment. | Passed covering smoke checks; final captures inspected below. |
| Parity documents mix historic and current claims | Add `docs/comparison/README.md` as a dated cross-platform status index, preserve original reports, and add a follow-up link to the Windows report. Update user/developer History notes. | Local report links resolved; historical evidence retained. |

## Original desktop failures

The original December 11 report recorded 179 failed desktop tests. Their original TRX was inspected; failures belonged to eight classes. The complete classes were rerun against the unchanged starting source using:

```powershell
./tools/Verify.ps1 -TestProject WinMon.Tests -TestFilter 'FullyQualifiedName~CpuAlternativeSelectionCharacterizationTests|FullyQualifiedName~CpuGuideCharacterizationTests|FullyQualifiedName~CpuLogicalSelectionCharacterizationTests|FullyQualifiedName~CpuTraceCharacterizationTests|FullyQualifiedName~GuideNavigationCharacterizationTests|FullyQualifiedName~MainWindowWorkflowCharacterizationTests|FullyQualifiedName~ResourceTrendGraphTests|FullyQualifiedName~TemperatureChartTests'
```

Completed exit 0. Passed: 1,151, Failed: 0, Skipped: 0. Build completed with zero warnings/errors. Runtime: 5 minutes 30 seconds including build. Results: `artifacts/verify/20261212-141538-461-desktop/tests/WinMon.Tests.trx`.

This does not establish why the original failures occurred. Passing isolated classes does not resolve a possible suite-order or shared-state dependency. No assertions were weakened and no tests disabled.

## Full verification

```powershell
./tools/Verify.ps1 -Smoke feature,snapshot,search,capture
```

Completed exit **0**, **Passed: 13,145, Failed: 0, Skipped/not executed: 45**, across all **12 test projects**. The verifier reported no unexpected skips. Solution and benchmark builds completed with zero warnings/errors. Final results: `artifacts/verify/20261212-143602-671-desktop/`. The current complete suite does not reproduce the historical 179 failures; their original cause remains unproven.

| Smoke mode | PNG files |
| --- | ---: |
| feature | 145 |
| snapshot | 72 |
| search | 9 |
| capture | 96 |

[Machine-readable project counts](verification-summary.json). Skip counts use individual TRX outcomes because the adapter's aggregate notExecuted counter reports zero. Counts of not-executed tests include the repository's expected explicit, platform, installed-service and signing prerequisites; they are not claims that those prerequisites were exercised.

## Native platform handoffs

The independent native macOS and Linux reports are committed and have 31 and 34 screenshots respectively. The macOS app's accessibility crash was subsequently fixed in `10c43bd`, which records native validation. The Linux app's Preferences owner guard was added in `22a86ca`, but current native repetition of the original workflow remains outstanding. Current inspected checkouts were macOS app 6.0.4/build 98 and Linux app 6.1.1.

Copyable native implementation/verification prompts are supplied separately. The macOS app should address connection-row accessibility names and thermal availability presentation; the Linux app should verify Preferences ownership and address legend, Jobs sizing, snapshot overlap and historical Connections states. Both should refresh their historical parity trackers with dated status and return follow-up reports/screenshots from current builds.

No current native macOS or physical Linux validation is claimed by this Windows task. Mixed-DPI transitions, screen-reader speech, sensor calibration, distribution/signing and long-run acceptance remain outside this follow-up unless expressly documented later.

## Focused verification and performance

The corrected minimum-size layout passed the focused verifier with 16 passed, zero failed/skipped, plus 96 capture-smoke renders and nine search-smoke renders; overall exit 0. Results are in `artifacts/verify/20261212-143115-831-desktop/`. The final duplicate-timestamp suppression was added after inspecting those images; the final full verifier covers that last adjustment. An earlier full candidate verification was stopped after revealing layout regressions; that interrupted run is not a passing verification result. The assertions and minimum-size requirements were retained.

Four alternating baseline/candidate History benchmark pairs used the repository harness: 400 warm-up frames and seven measured batches of 60. Median-of-run medians were 14.262 ms before and 14.445 ms after (+1.28%), with overlapping per-run ranges of 13.529–14.357 ms and 14.221–14.941 ms. Median allocation fell from 2,663,327 to 2,657,200 bytes/frame (−0.23%). This synthetic selection/layout/content-render sample does not establish a material timing regression and excludes native collection/compositor work. It does not measure every selected-moment scroll position. Raw results: [summary](performance/windows-followup-2026-12-12/summary.json), with four before/after JSON pairs alongside it.

## Inspected final captures

English Dark/Light captures from the freshly built 6.0.3 checkout, not the installed application. PNG dimensions below are actual captured pixels. Capture smoke exercises synthetic incident save/load, selection, refresh, focus and minimum-size layout. Search smoke uses live process data. The register distinguishes native-composed gallery windows from diagnostic WPF images. Actual mixed-DPI transitions and end-to-end manual Save/Open picker interaction are not certified by these smoke captures.

| Capture | Pixels | Evidence |
| --- | --- | --- |
| [flight-recorder-moment-dark-1000.png](assets/windows-followup-2026-12-12/flight-recorder-moment-dark-1000.png) | 1000 × 760 | Synthetic saved incident; native-composed smoke window |
| [flight-recorder-moment-dark-620.png](assets/windows-followup-2026-12-12/flight-recorder-moment-dark-620.png) | 620 × 540 | Synthetic saved incident; native-composed smoke window |
| [flight-recorder-moment-light-1000.png](assets/windows-followup-2026-12-12/flight-recorder-moment-light-1000.png) | 1000 × 760 | Synthetic saved incident; native-composed smoke window |
| [flight-recorder-moment-light-620.png](assets/windows-followup-2026-12-12/flight-recorder-moment-light-620.png) | 620 × 540 | Synthetic saved incident; native-composed smoke window |
| [flight-recorder-dark-620.png](assets/windows-followup-2026-12-12/flight-recorder-dark-620.png) | 620 × 540 | Synthetic saved incident; native-composed smoke window |
| [flight-recorder-light-620.png](assets/windows-followup-2026-12-12/flight-recorder-light-620.png) | 620 × 540 | Synthetic saved incident; native-composed smoke window |
| [process-sort-Threads-grouped.png](assets/windows-followup-2026-12-12/process-sort-Threads-grouped.png) | 836 × 840 | Live process readings; diagnostic WPF capture |

At minimum size, explanatory text and readings are scrollable while the contributor table remains available. Normal-size readings use the additional space. Absolute frozen-axis labels no longer overlap a duplicate selected-marker timestamp; the selected moment stays immediately below the chart. The I/O inset keeps the sorted Threads heading distinct without reducing process-name column width.
