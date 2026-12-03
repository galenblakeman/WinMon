# MCP system diagnosis

WinMon MCP accepts a symptom and, optionally, the time it happened. Its report pairs a short verdict and next check with timestamped observations and source coverage. Existing individual diagnostic tools remain available for follow-up.

## Evidence

Live triage takes a bounded sample from the shared sampler. It checks machine CPU, committed memory, selected-disk response time and the busiest GPU engine. When shared disk latency is missing, the existing bounded volume probe can supply a separately timestamped reading. Thresholds guide triage. The top contributor is selected from the same sample as a CPU or memory peak and identifies an observed resource user. Attribution of the symptom requires further evidence. The response includes at most 16 timeline points. Peak and coverage calculations use all valid observations in the requested window.

Retrospective triage reads the existing session buffer and automatically checks the standard desktop Captures directory. It checks the requested instant against each chronological run of wall-clock timestamps in the recording and uses readings from the matching run. When a clock adjustment repeats the requested time, the result flags ambiguity and uses other sources. Each metric retains the higher peak from the session or matched bundle, with its source and coverage. Sample coverage measures the union of recorded intervals per metric inside the requested window. A desktop trend minute's coverage and peak describe the whole bucket. The response indicates when bundle discovery was limited.

Recurring crash and application-hang triage reuses the Windows Application log reader and failure grouping. The response includes the sampled log window and oldest retained event, counts, up to five version pairs per group, and the currently available evidence around the leading group's latest failure. Nearby resource pressure supplies timing context for an application failure.

## Standalone recorder evaluation

The desktop's automatic capture already provides detailed pre-incident history while the desktop runs. MCP-only diagnosis can look back within its current session buffer and query retained Windows events after reconnecting. Capturing resource and process telemetry across client exits would require a separately owned Windows process. Attaching continuous capture to each MCP server instance would multiply collection across open clients and still miss periods when clients were closed. Leave an MCP-only recorder for a separate opt-in design with a single owner, explicit retention and disk limits, and an observed idle CPU and disk budget. This release uses existing bounded capture sources.

## Result

The standalone read-only server exposes one symptom-driven tool for live, past and recurring failures. Support output omits raw event text, paths, process identities and endpoints by default and can also withhold app, module and resource names. Follow-up guidance points to WPR/WPA or application-specific evidence when WinMon's observations cannot establish a cause. The workflow uses the existing collector lifetime and archive formats.

The audit follow-up keeps saved event metadata and supplements incomplete saved coverage with the bounded Windows event query. It keeps only one copy of matching events as displayed. The live diagnosis fallback uses the shared bounded latency probe. The physical disk temperature probe remains part of the live resource health tool.
