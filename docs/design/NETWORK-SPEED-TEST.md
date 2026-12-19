# Network Speed Test

**Tools → Network Speed Test…** starts an independent WinMon window and reactivates it if it is already open. Use the startup argument `--network-speed-test` to launch it directly.

## Measurement

The provider defaults to M-Lab. Switching providers clears the readings and consent so the next run uses the selected provider's disclosure. The selector is disabled during a run.

### M-Lab

After the user consents and starts the test, WinMon uses the M-Lab Locate v2 endpoint to select a nearby NDT7 server. Both phases use the returned secure WebSocket URLs for that server. The download uses locally received payload bytes. The upload uses server-reported bytes and elapsed time. The first usable upload report selects the counter for the entire phase. If that report carries both counters, WinMon selects application bytes. M-Lab reports TCP bytes received, which include WebSocket and TLS overhead. Each chart point is a throughput measurement over an interval. The summary shows the average over the whole phase. The chart uses elapsed time since the start of each transfer, excluding discovery and connection setup. A shared 0–10 second axis aligns both traces at their starting times and clips late samples at the right edge. Download and upload have independently scaled Mbps axes. TCP latency is the lowest round-trip time reported by the server during either phase. The data total combines the download payload with the selected upload counter.

[M-Lab NDT7 specification](https://github.com/m-lab/ndt-server/blob/main/spec/ndt7-protocol.md) · [Locate v2](https://github.com/m-lab/locate/blob/main/USAGE.md)

### Cloudflare

WinMon sends HTTPS requests to Cloudflare's published download and upload measurement endpoints. It warms the connection with a zero-byte download, then uses the median duration of three more zero-byte requests for HTTP latency. Transfer samples grow in size until a request takes at least three quarters of a second, the phase has run for eight seconds, or the sizes are exhausted. Each size gets up to two requests. The final throughput uses the combined payload and duration of requests at the largest completed size. The data total counts payload from all completed transfer requests, up to 144.4 MB across both directions. The chart uses per-request rates. Both traces start at zero, and the time axis rounds up from the longer elapsed phase to a labeled tick. It spans at least one second and fits the last completed request. WinMon uses only the measurement endpoints and keeps the calculated results locally.

[Cloudflare measurement endpoints](https://github.com/cloudflare/speedtest#config-options) · [Cloudflare speed test privacy information](https://speed.cloudflare.com/)

### Cancellation

Each provider bounds its network phases with deadlines. User cancellation stops the active operations. Closing the standalone window ends its process. The diagnostic log records the provider, phase and exception type for failures. Provider tokens and full request URLs stay out of the log. WinMon keeps the results and consent in memory for the window session.

## What landed

The Stress Test layout informed the standalone window and its status footer. The throughput chart fills the central area and overlays the sequential download and upload phases as solid and dashed lines, respectively. The download scale is on the left, and the upload scale is on the right. The server is selected automatically, and the latency tile uses the server’s measured TCP minimum. The mockup used an idle-latency label and showed a server selector. The smoke run uses simulated results and exercises the window without contacting the provider.

The provider selector offers Cloudflare alongside automatic M-Lab. The window explains how the selected provider measures throughput and labels the latency tile for that provider. The smoke run checks that switching providers clears consent, that a 1.6-second Cloudflare phase fits on a two-second axis, and that a completed request beyond ten seconds is visible. It also checks the interrupted M-Lab result and copied text. M-Lab retains usable measurements after an abrupt disconnect or transfer deadline and labels the result interrupted. A direction without usable measurements appears unavailable.

The smoke sequence groups checks by provider and run state. A focused before-and-after coverage run reduced the highest CRAP score in the smoke file from 181.22 to 28.46. Both runs produced the same seven screenshots and completion report. Eight focused network-speed tests passed.

Start test and Run again use the theme accent shared with the other test dialogs. After a completed run, Copy result captures the provider, server, download and upload speeds, latency and transfer total as plain text.
