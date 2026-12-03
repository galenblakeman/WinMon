# Network service reliability audit fixes

The all-process rate window begins after the first active administrator subscription widens collection. When the last administrator leaves and another arrives later, a new window starts. Account-scoped rates continue on the shared collector. A packet that predates the present PID owner's creation uses a retained lifetime when one matches. Otherwise, the service reports incomplete coverage for the dropped bytes.

The service accepts up to eight active pipe handlers. Its spare pipe continues to anchor the local endpoint while closing excess connections. If a listener failure ends the accept loop, active handlers are cancelled and release their subscriptions before the error returns to the service host. Suspend and resume are queued in order so ETW startup and shutdown run off the service callback thread.

The snapshot writer reuses the serialized payload when it fits the two-mebibyte frame. Oversized replies preserve process rows and trim flows in the existing order. Callback tests use the same endpoint-aware packet path as production.

The changes landed in the collector, subscription manager, pipe server and host, with focused service and protocol tests. The spare listener closes excess connections immediately. A client can retry after a slot opens. Native ETW and an installed service's power cycle require separate acceptance.
