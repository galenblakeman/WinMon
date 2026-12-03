# Memory pressure in Longer trends

Longer trends offers independent plots for physical memory used, commit utilization and paging reads per second. Commit utilization is committed bytes divided by the recorded commit limit. Paging reads are the Windows memory counter already collected in detailed samples. Each series records its own time-weighted average, coverage and observed peak. An absent counter leaves a gap, and a measured zero stays visible.

The existing minute archive retains the two new metrics with appended identifiers. The current reader opens earlier archives and leaves older minutes blank for the new series. A peak can open the matching detailed observation or saved incident at the same timestamp. Commit and paging remain separate from the physical memory chart.

MCP historical diagnosis reports commit and paging directly from available detailed samples. Timestamp-based diagnosis can fill missing memory-pressure measurements from overlapping desktop minutes. Aggregate rows retain their own source, coverage and peak timestamp. Commit uses the existing 90% triage threshold. Paging is contextual and has no generic threshold. Detailed observations determine the detailed verdict when aggregate rows are added. Explicit incident-file diagnosis continues to use its own recording.

## What landed

Desktop Longer trends, the shared archive, CLI trend queries, MCP trend queries and historical MCP diagnosis expose the new readings. Earlier archives preserve their existing fields and gain new measurements as sampling continues.
