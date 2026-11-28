# Connections capture cost

On machines with many sockets, WinMon used a lot of CPU whenever endpoint collection ran. It runs every second, even when the Connections tab is hidden. With traffic monitoring on, the network service's CPU also rose with packet rate. This change lowers both costs without changing what either one reports.

## Where the time went

A loopback load generator holding 10,000 TCP pairs (20,000 rows) raised the Release app from 43 to 195 ms of CPU per second. Almost all of that came from `WindowsConnections.Capture()`. Windows builds the whole owner-PID table on every `GetExtendedTcpTable`/`GetExtendedUdpTable` call, including the size probe. The old capture probed and read each table twice: once to find endpoint owners, then again for the rows it kept. It parsed both passes fully and opened every owner process twice. The UI-thread cost of the Connections view stayed small, even at 20,000 endpoints.

In the network service, each packet event formatted two endpoint strings from new `IPAddress` objects. The ledger then hashed them twice, first to check the flow cap and then to add the bytes.

## Design

- **One table build per table per tick.** `WindowsConnections.Reader`, owned by `WindowsFrameSource`, reads straight into the previous tick's buffer. A first read, or a table that outgrew the buffer, falls back to the original probe-and-read path and keeps 25% extra room. The static `Capture()` still exists for one-off diagnostics.
- **One parse and one ownership probe.** The parsers read spans of the reused buffer. A probed creation token is kept if the process started at least 100 ms before the tables were read, or if the same token held that PID at the previous tick's probe. In both cases the process held the PID when the table was read. A reused PID still gets no token, so it cannot acquire process actions.
- **Shared unchanged rows.** The reader returns the previous tick's object for every row whose values did not change, and the previous list itself when nothing changed, so retained history holds one copy of a stable connection. Two dictionaries are swapped each tick rather than allocating one per tick.
- **Endpoint text once per pair.** The ETW worker caches formatted address/port text, up to 16,384 entries, and clears the cache when it is full. The ledger looks up a flow once per packet. A packet for a known flow always counts, and a new flow still needs room under the 8,192-flow cap.
- **Pooled snapshot reads.** The app reads each local service message into a rented buffer. A traffic snapshot arrives every second, and at the 8,192-flow cap it is 1.6 MiB, so a fresh array each time landed on the large object heap.

## What landed

As designed. At 10,000 pairs, capture fell from 164 to 49 ms and from 13.2 to 6.2 MiB allocated per call. Whole-app CPU fell from 195 to 95 ms per second, and Gen2 collections from 26 to 15 per minute. Per-packet managed work in the service fell from 111 to 60 ns, and from 185 to 81 bytes allocated. That is about a tenth of the service's measured per-event cost. TraceEvent parsing and dispatch make up most of the rest, and were left alone. The remaining capture cost is the single Windows table build, which grows with socket count. Sharing unchanged rows lowered the managed heap from 62 to 44 MiB and private bytes from 109 to 93 MiB at 10,000 pairs. It did not change CPU or the number of Gen2 collections, so retained rows were not what triggered them. With the extra CPU now almost all in the table build, collections no longer matter for CPU. At the flow cap, the snapshot path costs about 19 ms per second in the service (snapshot, size fitting and serialization) and 23 ms in the app (decoding). Pooling the read buffer removed the Gen2 collections it caused: 8–9 per 60 messages became none. The protocol and its size fitting were left alone.
