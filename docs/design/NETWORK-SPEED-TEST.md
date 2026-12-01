# Network Speed Test

**Tools → Network Speed Test…** starts an independent WinMon window and reactivates it if it is already open. Use the startup argument `--network-speed-test` to launch it directly.

## Measurement

After the user consents and starts the test, WinMon uses the M-Lab Locate v2 endpoint to select a nearby NDT7 server. Both phases use the returned secure WebSocket URLs for that server. The download uses locally received payload bytes. The upload uses bytes reported by the server. Each chart point is a throughput measurement over an interval. The summary shows the average over the whole phase. The chart uses elapsed time since the start of each transfer, excluding discovery and connection setup. A shared 0–10 second axis aligns both traces at their starting times and clips late samples at the right edge. Download and upload have independently scaled Mbps axes. TCP latency is the lowest round-trip time reported by the server during either phase. The data total covers application payload in both directions.

Discovery, connections and transfers have independent deadlines. User cancellation stops the active operations. Closing the standalone window ends its process. Provider tokens and full request URLs stay out of WinMon’s diagnostic log. WinMon keeps the results and consent in memory for the window session.

[M-Lab NDT7 specification](https://github.com/m-lab/ndt-server/blob/main/spec/ndt7-protocol.md) · [Locate v2](https://github.com/m-lab/locate/blob/main/USAGE.md)

## What landed

The Stress Test layout informed the standalone window and its status footer. The throughput chart fills the central area and overlays the sequential download and upload phases as solid and dashed lines, respectively. The download scale is on the left, and the upload scale is on the right. The server is selected automatically, and the latency tile uses the server’s measured TCP minimum. The mockup used an idle-latency label and showed a server selector. The smoke run uses simulated results and exercises the window without contacting the provider.
