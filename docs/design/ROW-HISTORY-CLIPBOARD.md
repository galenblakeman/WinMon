# Row history clipboard summaries

A user investigating one row can paste a short timeline into a support ticket from its context menu. The displayed window supplies the duration. Capture uses the selected moment as its end. A menu keeps the row and history it opened with when live refresh changes a row or selection.

- **Processes** shows the CPU, memory and I/O peaks with their observation times. Individual rows use the process lifetime. Grouped rows use the executable grouping and report summed private memory.
- **Services** shows observed state and PID changes by service name. Resource peaks describe the host or the selected worker. A long sequence keeps the first five entries and the latest entry.
- **Connections** shows the first and last active samples and peak rate for receive and send separately. These are delayed app-level rate samples. Each direction gives its available sample count.

## What landed

The row menus reuse the existing clipboard path. Formatting runs on demand over the displayed retained samples. Connection history copy targets app rows with process traffic monitoring. The clipboard report includes timestamps with the local UTC offset.
