# Native parity comparison status

Reviewed December 12, 2026. These reports are dated evidence, not acceptance of later builds. Feature availability and measurement meaning vary by operating system; identical percentages or chart heights are not proof of equivalent measurements.

| App | Native report | Evidence | Follow-up |
| --- | --- | --- | --- |
| WinMon | [December 11 Windows report](native-windows-2026-12-11.md) | 6.0.3; 30 screenshots; build passed; full verification failed with 179 desktop test failures | [December 12 follow-up](native-windows-followup-2026-12-12.md): current source fixes and verification |
| MacMon | [December 11 macOS report](https://github.com/galenblakeman/MacMon/blob/a2b39d5/docs/comparison/native-macos-2026-12-11.md) | Native 6.0.3; 31 screenshots; automated verification passed, Saved incidents Open crashed with accessibility inspection active | Fixed in `10c43bd`, whose commit records native Dark/Light retesting. Current inspected checkout is 6.0.4/build 98. Connection-row accessibility naming and unavailable-thermal presentation still need follow-up. |
| LnxMon | [December 11 Linux report](https://github.com/galenblakeman/LnxMon/blob/2a2d000/docs/comparison/native-linux-2026-12-11.md) | Native 6.1.0; 34 screenshots; 250 tests passed; one Preferences owner crash | Visible-owner guard added in `22a86ca`; native replay of the original workflow remains outstanding. Current inspected checkout is 6.1.1. Network legend, minimum-size Jobs, History snapshot overlap and historical Connections status need follow-up. |

MacMon's `docs/PARITY-STATUS.md` and LnxMon's `docs/PARITY.md` retain older targets and claims. Use the native reports and subsequent source fixes to assess current work; retain the older records as history. The Windows report used older sibling checkouts than the independent native reports. Its statement that Mac native acceptance was unavailable applies only to that Windows session.

## Remaining acceptance

- Windows full verification now passes (13,145 passed, zero failed, 45 expected not-executed tests), including the original eight classes and four covering smoke modes. The historical failure cause is unproven; current complete-suite acceptance is recorded in the follow-up.
- Obtain current native Mac/Linux follow-up reports after their scoped fixes. Repeat the original crash routes, not only build and headless checks.
- Match English Dark/Light, normal/minimum window sizes and Compact. Check process grouping/pins, background work, Startup, Connections, Usage, selected History, incident save/reopen, CSV and keyboard focus. Identify source commit, executable version, device selection, dimensions, display scale and live/fixture data.
- Keep mixed-DPI, other hardware/drivers, accessibility clients, Wayland, distribution/signing and long-run behavior explicitly unverified unless separately exercised.

Do not replace historical screenshots or test results with later results. Add dated follow-ups and status links.
