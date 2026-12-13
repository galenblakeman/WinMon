# Native parity comparison status

Reviewed December 12, 2026 after fetching the pushed native follow-ups. Results are dated evidence for the tested sources below, not acceptance of subsequent edits. Measurements retain their native meanings; equal percentages or chart heights do not prove equivalent measurements.

| App | Tested source and follow-up | Recorded verification | Finding disposition |
| --- | --- | --- | --- |
| WinMon 6.0.3 | `b048dd48`; [Windows follow-up](native-windows-followup-2026-12-12.md) | 13,145 passed, zero failed, 45 expected not executed; four smoke modes / 322 images; seven selected captures and raw History performance measurements retained | Frozen clock labels, clipped evidence and I/O/Threads spacing fixed. Complete suite passes; cause of the historical 179 failures remains unproven. |
| MacMon 6.0.4 / build 98 | [`dcd1800` native macOS follow-up](https://github.com/galenblakeman/MacMon/blob/dcd18004559312cc0c57354dfb5b1ac55b585545/docs/comparison/native-macos-followup-2026-12-12.md) | Native gate passed: 1,028 Mac tests / one gallery skip, 313 host tests and 27 Python tests; fresh bundle/native smokes passed; 38 screenshots | Saved-list crash fix revalidated in Dark/Light with AX active. Connection-row names and recording-based thermal overlays fixed. Separate History comparison-row AX naming defect remains. |
| LnxMon 6.1.1 | [`6aa70fd` native Linux follow-up](https://github.com/galenblakeman/LnxMon/blob/6aa70fdb153eba62c087aebdd0c6b1b8c670cecd/docs/comparison/native-linux-followup-2026-12-12.md) | 362 core/CLI/MCP tests passed; eight native owner and eight control-label assertions; x64 desktop/package/headless smokes passed; 18 screenshots | Preferences owner guard verified. Network legend, inline History snapshot and collapse indicators fixed on X11; Jobs and historical Connections context improved. NuGet vulnerability-feed validation remains outstanding. |

The native Mac/Linux results above come from their committed native reports; they were not rerun on Windows. This consolidation checked source diffs, resolved all 44 Mac and 19 Linux relative report links and inspected representative thermal, minimum-Jobs and minimum-History captures. The Mac gate includes an existing Swift deprecation warning; it is not a claim that every tool emitted zero warnings.

## Remaining acceptance

- Fix Mac History comparison-row accessibility names, which still expose generated `HistoryComparisonRow` text. Actual VoiceOver speech remains untested.
- Repeat Linux normal locked restore/package validation with the NuGet vulnerability feed reachable. The successful package build used `NuGetAudit=false` after NU1900; its checksums and smokes do not substitute for the missing audit.
- Linux native acceptance is X11. The blank indicator was reproduced and fixed there; original WSLg and native Wayland rendering remain unverified. Minimum-size Jobs now shows two complete rows by default, with crowded chart labels; custom splitter positions need broader acceptance. The temporary native owner/control harness does not provide a retained desktop test suite.
- Match-state English Dark/Light walkthroughs and save/reopen/CSV checks are recorded by both native follow-ups. Mac minimum-width checks cover the dashboard, not all tabs. Screen-reader speech, mixed DPI/Retina, additional hardware, sleep/reboot, long retention, distribution/signing and other limits remain as each report states.

## Historical evidence

[December 11 Windows](native-windows-2026-12-11.md) · [December 11 macOS](https://github.com/galenblakeman/MacMon/blob/a2b39d5/docs/comparison/native-macos-2026-12-11.md) · [December 11 Linux](https://github.com/galenblakeman/LnxMon/blob/2a2d000/docs/comparison/native-linux-2026-12-11.md)

The independent reports used different sibling checkouts. The Windows report's statement that Mac native acceptance was unavailable applies to that Windows session. MacMon's `docs/PARITY-STATUS.md` now scopes older sections as historical and links its December 12 follow-up. LnxMon's `docs/PARITY.md` links its follow-up and updates implemented capabilities while retaining December 6 target references. Keep original screenshots and test results intact; add dated follow-ups rather than replacing them. These reports do not establish complete parity or release readiness.
