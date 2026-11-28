# Network service audit fixes

An event at or before a process's verified creation time can still match a retained exited lifetime. The event cannot block subsequent packets from the currently verified process. A confirmed exit or replacement closes the old lifetime at its last proven boundary. An inconclusive creation query keeps the old lifetime pending and withholds unverified traffic. A later successful query for the same creation time resumes the existing counters. A stop during that gap still closes at the earlier verified boundary so an intervening process cannot inherit another account's traffic.

The reconciliation tick samples ETW loss once for all readers. A lower native counter resets the ledger and both ownership caches together. Events queued before the reset cannot repopulate the new generation.

The endpoint table frees a slot when the last traffic bucket for that pair expires. After idle reclamation starts, new entries get a collector-generation-local counter epoch. Updated clients can identify a recreated pair even if its first raw counter is larger than the last reading from the old entry. Older clients receive process totals and uninterrupted endpoint counters. Their flow coverage is marked incomplete when epoch-bearing entries are omitted.

## What landed

The collector, ledger and client changes use the existing protocol version with additive flow-counter capability negotiation. The service host applies process permissions through the shared implementation. Regression coverage exercises transient recovery, PID reuse, stale events, loss resets, flow reclamation and mixed-version snapshots.

Focused verification passed 393 service tests, including the Windows named-pipe integration tests, and 82 portable network-session tests. Full verification was skipped at the user's request. The elevated ETW case and installed-service behavior remain unverified. Synthetic before-and-after measurements are in [performance history](../PERFORMANCE-HISTORY.md#network-service-flow-reclamation-november-28-2026).
