# Row history clipboard summaries

A user investigating one row can paste a short timeline into a support ticket from its context menu. The displayed window supplies the duration. Capture uses the selected moment as its end. A menu keeps the row and history it opened with when live refresh changes a row or selection.

- **Processes** shows the CPU, memory and I/O peaks with their observation times. Individual rows use the process lifetime. Grouped rows use the executable grouping and report summed private memory.
- **Services** shows observed state and PID changes by service name. Resource peaks describe the host or the selected worker. A long sequence keeps the first five entries and the latest entry.
- **Connections** shows the first and last active samples and peak rate for receive and send separately. These are delayed app-level rate samples. Each direction gives its period total, average and available sample count. A timeline averages the rates in up to ten slices, and a table lists the ten busiest remote addresses.

## What landed

The row menus reuse the existing clipboard path. Formatting runs on demand over the displayed retained samples. Connection history copy targets app rows with process traffic monitoring. The clipboard report includes timestamps with the local UTC offset.

## Traffic by remote address

The first Connections copy gave only app-level rates, although retained captures already hold traffic for each endpoint pair. The copy now sums that counter growth by remote address and protocol, with no extra collection. It runs only when the action is chosen.

- Endpoint-pair counters start when WinMon first sees the pair, so address totals are minimums (≥). Traffic the app total includes beyond them appears as not matched to an address.
- A counter that goes backwards or a pair missing from the previous capture counts from zero. Traffic before the first capture in the period is left out.
- Only the newest counter session is counted, because the app total covers only that one.
- With **Since start**, the total covers the retained history the copy describes, not the longer total in the row.
- Captures reduced to traffic baselines hold no endpoint pairs. They are skipped, and the text gives the period the addresses cover.
- The copy includes remote IP addresses, as Copy details already did. Host names are not looked up, because that would send DNS queries.

Live Copy details uses the same endpoint table as Capture reports, with rates, bytes and flows the endpoint poll missed. Properties shows the same traffic on a line under each connection, because nine columns wrap in its window. Both list every endpoint. Without endpoint-pair traffic they keep the original five columns.
