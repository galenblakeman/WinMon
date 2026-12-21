# Ask AI and MCP capability parity

## Goal

Bring the desktop Ask AI assistant and WinMon MCP diagnostic server to comparable evidence coverage without making either host depend on the other. Keep desktop approval, settings, and presentation separate from MCP transport, pagination, and response budgets.

## Implementation loop

Work in priority order, one coherent change at a time. Add focused NUnit regression tests for each capability, run the affected tests, and update the user and developer guides and the Claude diagnostic skill as appropriate. For this implementation pass, leave changes uncommitted as requested. Preserve unrelated working-tree changes. Record completed items and any intentional differences below.

### Priority 1

- [x] Discover and use Background Collection trend archives from MCP by default, avoiding overlapping coverage and preserving explicit archive selection.
- [x] Expose live memory pressure and GPU memory telemetry through the MCP system snapshot.
- [x] Add a read-only MCP system event summary using the same curated classification as Ask AI.
- [x] Add MCP network reliability summaries of retained probe observations.
- [x] Add bounded, cancellable performance sampling to Ask AI.
- [x] Expose recording status and coverage to Ask AI.

### Priority 2

- [x] Add MCP executable signature verification with lifetime checks.
- [x] Support rolling 12- and 24-hour desktop app usage in MCP.
- [x] Add read-only MCP startup application inventory.
- [x] Expose parent process information and process start time in MCP.
- [x] Add named or lifetime-specific retained desktop process history queries.
- [x] Extend Ask AI incident recording to support user-approved threshold triggers (CPU/GPU/memory/commit percentages).
- [x] Extend Ask AI resource history metrics, process rankings, and detailed incident inspection (disk temperature, thermal/performance limit state, thread/handle rankings and paged frozen incident observations).

### Priority 3

- [x] Add bounded local port ownership queries without unrelated endpoint disclosure to MCP.
- [x] Add sanitized read-only automatic capture rule inspection to MCP.
- [x] Expose additional GPU health detail in MCP and multi-adapter health in Ask AI.
- [x] Complete the bundled Claude skill's guidance for existing and newly added tools.
- [x] Verify equivalent event and probe evidence/coverage across both interfaces using shared deterministic fixtures.

## Boundaries

- Keep `MonCore` portable and use `MonCore.Windows` for Windows-specific evidence. Prefer existing shared collectors and projection helpers where they fit.
- Do not expose preference mutations or unrestricted endpoint, path, or credential disclosure through MCP.
- Preserve each host's sampling ownership, coverage semantics, cancellation, disclosure controls, and existing response compatibility.
- Treat missing observations as unknown rather than zero; do not count overlapping archive samples twice.
- Use focused verification while iterating. Perform the repository's broader verification and relevant visual smoke checks before declaring the complete goal finished.

## Landed and deviations

MCP adds seven read-only tools and extends existing responses without adding mutation APIs. Startup registration does not claim measured boot impact. The desktop and background trend archive merge prefers desktop per metric/minute; recent detailed history uses background resource-only evidence only when there is no valid desktop observation in the requested window. Explicit archive selection remains exclusive. Rolling usage uses completed UTC minutes from the desktop archive only. Conditional Ask AI recordings retain the approved window and save only after a rule fires; they are not persistent background watchers.

Focused MCP and desktop tests verify the new projections, tool argument validation, privacy boundaries, archive coverage, capture approval and translation resources. The desktop timed-sampling workflow is tested with a controlled clock; the real MCP stdio integration test confirms discovery and invocation. Both hosts consume the same event and network-probe fixture and verify the same counts, coverage and latency. Broader cross-host equivalence for every measurement is not established by those fixtures. The existing HKCU registry-write test is blocked by sandbox permissions. The focused Store build was blocked by inaccessible NuGet vulnerability feeds (NU1900); the portable capture-rule tests passed. Full repository verification and native smoke checks remain outside this focused pass.
