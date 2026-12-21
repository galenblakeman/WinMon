# Collection resilience

December 15, 2026

## Problem

The December 15 desktop archive lost approximately 42 seconds of valid coverage during a CPU saturation burst. There was no corresponding app restart or logged sampling exception. This is evidence of delayed/invalid observations, not proof of which native operation blocked. The five-second CPU baseline limit correctly prevents averaging across an unmeasured interruption.

## Implementation

Keep CPU validity rules and the existing sampling thread priority. Isolate the optional SCM service catalog and IP Helper connection readers using `BoundedObservation<T>`. Each reader has one outstanding task and a 25 ms per-sample wait budget. If it has not finished, later samples return unavailable immediately without creating more tasks. Completed results from earlier calls are discarded, including their captured exceptions; they are never stamped as current. A fresh attempt can then run. Even an on-time completion is discarded if the sampling thread resumes after its freshness budget.

A review found that a per-reader limit did not survive source disposal: MCP stops sampling after 30 idle seconds, then creates new readers for its next session. `BoundedObservation<T>` now reserves one shared slot per observation type in the process before queuing work. Only the worker releases the slot, in `finally`, whether the native call succeeds or fails. Disposal does not release it. Replacement sources skip that collector until the old query returns; service and connection slots are independent. A failure to queue the task releases the reserved slot immediately.

The native readers are exclusively owned by their workers. Their buffers and observation reuse remain intact. Exceptions are captured inside the task, so an abandoned native call cannot produce an unobserved task fault. On-time exceptions retain their original types and stack through ExceptionDispatchInfo; frame-source error handling marks optional history unavailable. Disposal stops new submissions without waiting for an uncancellable Windows call. The one existing task can finish naturally; these readers own no persistent disposable handles, and their per-read SCM handles remain scoped inside Read.

Stage performance records now measure the caller's wait for these two optional collectors, not the worker's full native duration. Missing/timed-out values report Unavailable. CPU/resource counter timing remains synchronous.

## Verification and limits

Controlled tests hold a native-read substitute indefinitely while subsequent samples keep returning promptly, check that calls never overlap, discard late results, recover fresh data and preserve failure/retry behavior. Native before/after measurements are recorded in `docs/PERFORMANCE-HISTORY.md`.

The restart regression runs five complete `MonitorSession.Run`/cancel/dispose cycles with the first optional query blocked. It checks that samples still publish, all five sources are disposed, only one query starts, and a different collector type can still read. A sixth session recovers after the blocked query exits. Both successful and failed late completions are covered. Before the fix the regression failed on the second session with two queries started; after the fix all ten focused collector tests passed.

Initial implementation verification passed eight focused tests, including real CPU/memory collection with both optional readers blocked. All three selected smoke modes passed and representative PNGs were inspected. That full verification run was incomplete: two WPF missing-`CaptionButton` failures aborted the suite; all three cases selected from those two methods passed in isolation. The restart follow-up adds the two regression cases described above, bringing focused collector validation to ten passing tests. The performance history records the run locations and measurements.

The restart follow-up's full verifier passed all 1,080 Windows collector tests and 12,957 tests overall, then failed on four WPF missing-`CaptionButton` cases and aborted. Selecting the three affected methods separately passed all five cases. Full verification therefore remains incomplete; the reports and native measurement details are recorded in the performance history.

What landed: bounded isolation of service and connection enumeration in the shared Windows frame source, used by desktop, CLI and MCP paths. The resource-only collection service has its own sampler. Departure from a complete collector split: resource counters and CPU snapshot creation still run synchronously. A blocked resource counter, long runtime pause, OS descheduling or suspend can still create honest gaps. This does not identify or conclusively fix the original blocking operation, and the OS cannot guarantee the caller resumes at the wait deadline.

## Executable metadata follow-up

Executable file descriptions, publisher names and versions now load in batches of up to 256 paths on one process-wide worker. The sampling thread publishes process counters and names immediately and imports completed metadata on a later sample. Relaunches and path changes invalidate pending results for that path. A stalled metadata read holds its worker slot across sampler disposal. These changes landed in `ProcessAppNameProvider` and `WindowsCpuSampler`, with a regression that holds a file read open across samples and verifies that an invalidated result is discarded.

The same audit follow-up resets network gauge totals on a counter drop against the previous reading and marks the crash history cap only when another record exists. It removes the retired Windows boot-duration reader and combined volume-health method. LnxMon and MacMon use their own adapters and the portable shared packages.
