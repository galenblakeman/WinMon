# Background traffic in Connections

Background collection records hourly traffic per app, but only Ask AI and MCP could show it. Connections now lists
it in the app, beside the live traffic it extends.

## Design

- The traffic-period dropdown gains a **Background** group: **Last 12 hours**, **Last 24 hours** and **Last 7 days**.
  A separate preference, `ConnectionBackgroundHours`, stores the choice. The live period and sort stay as they were,
  and reports and Ask AI keep using the live period.
- `BackgroundTrafficView` replaces the prompt, headers and rows. It lists app, hourly bars, received, sent and share.
  Rates, endpoints and TCP/UDP counts are not recorded, so their columns, sorts and filters are hidden.
- Search and **Top** apply as in the live list. Other apps, which the collector folds together, stay last.
- Bars cover one hour, or six for seven days, on each app's own scale. Recorded time without traffic is a thin line
  and unrecorded time is a gap.
- A line above the list gives the recorded part of the period, missed traffic and whether other accounts are left out.
- A setup strip names the missing part (collector, network service or a network service update) and opens its
  Preferences page. Recorded rows stay visible under it.
- Capture shows its own moment, so it falls back to the live period and offers no Background group. Navigating to an
  app from another tab returns to live connections.
- Microsoft Store builds have neither service and do not show the group.

## Reading

`AppTrafficPeriod.Timeline` carries the recorded hours behind the totals. `MainWindow.BackgroundTraffic.cs` reads the
files off the UI thread when the period opens, once a minute while it is shown, and after Preferences closes. The view
receives one `BackgroundTrafficFrame` and rebuilds rows only for a new frame.

## What landed

Everything above. Departures and limits:

- There is no "while closed" period. The archive is hourly whether or not WinMon is open, so the coverage line says
  the period includes that time instead.
- The collector saves every five minutes, so the newest traffic can be missing.
- The proposed "See traffic from while WinMon was closed" link was left out. The dropdown is the only entry point.
- App names come from the current session's Usage. An app not seen this session shows its executable name.
