# WinMon design assets

- [Moving to ResourceMon](RESOURCEMON-BRIDGE.md) covers the footer offer, the pinned installer, and removing WinMon afterwards.
- [GPU memory per process](GPU-PROCESS-MEMORY.md) adds a sortable GPU mem column, and explains which Windows counter it reads.
- [Slow memory growth](MEMORY-GROWTH.md): hourly private-memory lows per running process, the rule for steady growth, and where it shows.

- [WinGet submissions](WINGET-SUBMISSIONS.md) describes publication timing and retry behavior.

- [Pop-out Monitor](POP-OUT-MONITOR.md) covers target identity, attributed readings, and the detached history chart.

- [Narrow dashboard](NARROW-DASHBOARD.md) covers the 600-DIP window minimum, Search, process counts, and meter headers.

- [Guided tour](GUIDED-TOUR.md) covers the Help submenu, anchored callouts, temporary view adjustments, and capture rule practice.

- [Ask AI implementation plan](ASK-AI.md) stages the docked assistant, provider setup, current readings, and reviewed automatic capture rules.
- [Ask AI local providers](ASK-AI-LOCAL-PROVIDERS.md) covers the grouped picker, local setup, and endpoint-scoped credentials.
- [Ask AI small model plan](ASK-AI-SMALL-MODEL.md) covers fine-tuning and testing a small local model, starting with Qwen3.5-2B.
- [Ask AI and MCP capability parity](AI-MCP-CAPABILITY-PARITY.md) tracks the diagnostic evidence parity work and intentional host differences.
- [Ask AI live regression remediation](ASK-AI-REGRESSION-REMEDIATION.md) records exact-observation history, live-scope isolation, per-disk data, desktop selection context and navigation fixes.
- [Charts in Ask AI replies](ASK-AI-CHARTS.md) describes inline CPU utilization, CPU and GPU temperature, disk latency, app usage, and app crash charts across all Ask AI providers.
- [Ponytail audit fixes](PONYTAIL-AUDIT-FIXES.md) records the capture, usage history, Ask AI, archive, service and network accounting changes.

- [Memory and probe capture rules](MEMORY-AND-PROBE-CAPTURES.md) extends automatic incidents to commit utilization, paging reads, and per-target probe latency and timeouts.

- [Collection resilience](COLLECTION-RESILIENCE.md) isolates stalled optional service and connection reads from CPU sampling.

- [Background collection in desktop setup](INSTALLER-BACKGROUND-COLLECTION.md) describes the opt-in task, signed setup flow and upgrade behavior.

- [Service removal during uninstall](SERVICE-UNINSTALL.md) records default service cleanup, opt-in background history deletion, and shared approval.

- [One approval for service updates](SERVICE-UPDATE-APPROVAL.md) describes the bounded elevated coordinator and independent service transactions.

- [Background collection](BACKGROUND-COLLECTION.md) describes continuous machine resource trends.
- [Recent background resource history](RECENT-BACKGROUND-HISTORY.md) describes rolling service checkpoints and startup chart backfill.
- [Background sensors and per-app traffic](BACKGROUND-SENSORS-TRAFFIC.md) adds temperatures, the CPU fan and per-account hourly app traffic to background collection.

- [Longer Usage periods](USAGE-PERIODS.md) adds the last 12 hours, the last 24 hours and 30 days to the Usage tab.
- [More startup sources](STARTUP-SOURCES.md) adds RunOnce entries, scheduled tasks and packaged apps to Startup Apps.
- [Reliability in History](RELIABILITY-HISTORY.md) lists crashes, hangs, unexpected shutdowns and disk errors with the logs' coverage.
- [Longer trends CSV](TRENDS-CSV.md) saves the minute averages and peaks shown in History.
- [Service startup type](SERVICE-STARTUP-TYPE.md) shows how Windows starts each service, without changing it.
- [Process tree and End process tree](PROCESS-TREE.md) covers the parent-child view and ending a process with everything it started.
- [Parent process in Properties](PROCESS-PARENT.md) names a process's parent, or says it is no longer running.

- [Shared Ask AI core](SHARED-ASK-AI.md) moves the provider protocol, tool-call streaming and chat history into portable `MonCore.Ai` for use by other hosts.
- [Portable MonCore reconciliation](PORTABLE-MONCORE-RECONCILIATION.md) inventories the macOS patch against the current shared core and records the package handoff.

- [Third-party licenses in About](THIRD-PARTY-LICENSES.md) records the license list, build variants and link behavior.

- [Shared CLI and MCP libraries](SHARED-CLI-MCP.md) records the WinMon-first extraction, package/API handoff, verification and later Mac integration scope.

- [Separate user guides](USER-GUIDES.md) records the App, CLI and MCP documentation split and legacy-link migration.

- [Startup apps and boot duration](STARTUP-APPS.md) covers the read-only registration inventory, Windows boot record and measurement limits.

- [MCP archive review and bounded capture](MCP-ARCHIVE-AND-CAPTURE.md) covers recorder evidence, multi-metric summaries, saved detailed history, and explicit incident recording.

- [MCP incident investigations](MCP-INCIDENT-INVESTIGATIONS.md) covers saved disk traces, incident comparisons and bounded targeted or background capture.
- [Local MCP approval](MCP-LOCAL-APPROVAL.md) covers per-call consent for sensitive reads and recording.
- [MCP live test fixes](MCP-LIVE-TEST-FIXES.md): GPU selection, traffic recording status, start times, UTC output, parallel calls and specific refusal reasons.
- [Secondary-drive sampling outside the desktop](SECONDARY-DRIVE-SAMPLING.md) records how MCP and background collection choose their two volume targets.

- [Volume I/O incident traces](VOLUME-IO-INCIDENTS.md) covers physical disk attribution during automatic incidents.

- [Network latency probes](NETWORK-LATENCY-PROBES.md) records scheduling, per-target outcomes and navigation in History.

- [Memory pressure in Longer trends](MEMORY-PRESSURE-TRENDS.md) covers commit utilization and paging reads across the desktop and historical MCP diagnosis.

- [History recovery and saved incident discovery](HISTORY-RECOVERY-AND-INCIDENTS.md) covers detailed checkpoints, the History list, and explicit MCP diagnosis inputs.

- [MCP system diagnosis](MCP-SYSTEM-DIAGNOSIS.md) describes symptom-driven investigation, source coverage, and support reports.

- [Performance Tests](PERFORMANCE-TESTS.md) covers the shared test window, navigation, and run lifetime.

- [Optional performance log](PERFORMANCE-LOG.md) describes bounded desktop recordings of sampling cadence, dispatcher delay, history updates and dashboard work.
- [Row history clipboard summaries](ROW-HISTORY-CLIPBOARD.md) covers support-ticket summaries for Processes, Services and Connections.

- [Keyboard shortcuts dialog](KEYBOARD-SHORTCUTS.md) covers the Help menu reference and the contexts where each shortcut works.

- [Standalone stress test](STRESS-TEST.md) covers CPU and GPU workloads, telemetry, theming and worker lifetime.

- [Network Speed Test](NETWORK-SPEED-TEST.md) describes the standalone Internet throughput tool.
- [Memory Speed Test](MEMORY-SPEED-TEST.md) covers the standalone RAM benchmark and its measurement method.

- [CLI investigations and retained recordings](CLI-INVESTIGATIONS.md) covers headless incident capture, retained history and trends, and structured per-app traffic.

- [Ranked process row layout](RANKED-PROCESS-ROW-LAYOUT.md) keeps the same visual and automation elements attached as rankings update.

- [Startup counter warm-up](STARTUP-COUNTER-WARMUP.md) prepares the Windows performance counter provider while the main window opens.

- [MonCore audit fixes](MONCORE-AUDIT-FIXES.md) covers sampling backlogs, process ranking, automatic capture rules, and Usage and trend history.

- [Connections capture cost](CONNECTIONS-CAPTURE-COST.md) reads each endpoint table once per tick and removes per-packet endpoint formatting from the network service.
- [Chart readouts and CPU sensor setup](CPU-CHART-SENSOR-SETUP.md) moves resource toggles into the chart gear and adds a setup banner to live Focus: CPU.

- [Fan selection for expanded metrics](EXPANDED-METRIC-FANS.md) proposes choosing the motherboard and GPU fan channels shown in Full and Compact.

- [WPF diagnostic test runtime](DIAGNOSTIC-TEST-RUNTIME.md) keeps the native smoke workflows and removes repeated wait and render work from characterization tests.

- [Focus breakdowns](FOCUS-BREAKDOWNS.md) covers CPU kernel share, memory usage and commit, disk I/O and response lanes, and GPU dedicated memory.

- [Chart scales and network direction](CHART-SCALES-AND-NETWORK-DIRECTION.md) rounds the network scale in bytes, labels lane ranges, splits receive and send in Focus: Network and limits Overlay fills.

- [Scoped rules and disk response time](SCOPED-RULE-TARGETS-AND-DISK-LATENCY.md) adds independent targets and reports sustained volume latency.

- [Peaks in Longer trends](LONGER-TREND-PEAKS.md) preserves brief resource spikes and opens matching process evidence.

- [Automatic incident saving](AUTOMATIC-INCIDENTS.md) keeps a reopenable History recording beside each automatic capture report.

- [History Events sidebar](HISTORY-EVENTS-SIDEBAR.md) provides a resizable right pane and a persistent collapsed rail.

- [Services settings](SERVICES-SETTINGS.md) combines hardware sensor and per-process network controls with a visible live preview, following the compact mockup.

- [Devices settings](DEVICES-SETTINGS.md) groups disk, network and GPU targets with persistent manual GPU selection and Automatic as the default.

- [Sensors settings](SENSORS-SETTINGS.md) documents hardware sensor setup, temperature units, and drive and fan readings.
- [Installer sensor setup](INSTALLER-SENSOR-SETUP.md) documents the optional sensor service task and silent PawnIO prerequisite installation.
- [Service updates](SERVICE-UPDATES.md) sets separate automatic upgrade minimums for the sensor and network services and describes explicit enable and Repair.

- [Network collector corrections](NETWORK-COLLECTOR-CORRECTIONS.md) bounds inferred process lifetimes by native verification and keeps queue batches from starving reconciliation.
- [Network service audit fixes](NETWORK-SERVICE-AUDIT-FIXES.md) restores ownership verification after transient probe failures and bounds endpoint retention across long-running connections.
- [Network service reliability audit fixes](NETWORK-SERVICE-RELIABILITY.md) covers scope warm-up, late packet quality, pipe availability and power transitions.

- [CLI report corrections](CLI-REPORT-CORRECTIONS.md) gives archived activity an explicit date/time and bounds connection-report output work before formatting.
- [CLI activity and recovery changes](CLI-AUDIT-FIXES.md) covers report coverage, archive errors, settings retries and update staging cleanup.

- [Sampling recovery corrections](SAMPLING-RECOVERY-CORRECTIONS.md) keeps MCP process recordings alive through CPU collection failures and retries unavailable executable paths without repeated lookups every tick.

- [MonCore accounting corrections](MONCORE-ACCOUNTING-CORRECTIONS.md) isolates connection rate baselines and preserves portable executable identity and independent usage readings.

- [Optional counter recovery](OPTIONAL-COUNTER-RECOVERY.md) keeps optional counter failures local and connects service startup tests to the production loop.

- [Optional hardware sensors](HARDWARE-SENSORS.md) covers the separate optional service for CPU, motherboard, GPU, and NVMe telemetry. Physical hardware acceptance is tracked in the design.

- [Effective CPU clock](EFFECTIVE-CPU-CLOCK.md) derives the CPU clock from the rated clock and Windows processor performance, so it follows boost and idle instead of reporting a fixed rated clock.

- [GPU gauge clock and peak](GPU-GAUGE-CLOCK.md) shows live graphics frequency and temperature with a utilization peak in percent.

- [CPU and GPU temperature](TEMPERATURE.md) adds unprivileged GPU temperature, generic CPU performance limits and labelled system thermal-zone readings; its delivery record separates automated checks from native hardware acceptance.

- [Crash summaries](CRASH-SUMMARIES.md) groups the crash and hang events History already reads by signature, shown in History and exposed through a `crashes` CLI command and a `list_crashes` MCP tool.

- [Resource gauge centering](GAUGE-CENTERING.md) centers full-size and compact readouts while retaining their content width and the existing diagnostic tolerance.

- [Deferred shutdown close](DEFERRED-SHUTDOWN-CLOSE.md) prevents recursive closing when shutdown work completes synchronously.

- [Longer resource trends](LONGER-RESOURCE-TRENDS.md) proposes seven days of one-minute resource averages in History, with 24-hour/7-day views, explicit coverage and bounded local persistence.

- [Network rate recovery](NETWORK-RATE-RECOVERY.md) preserves recorded rates through UI delays and restores History/capture rules after traffic collection recovers.

- [Process control and system diagnostics](PROCESS-CONTROL-AND-DIAGNOSTICS.md) designs process command line/signer/user details, suspend/affinity/Efficiency mode actions, memory-pressure readings and Windows event markers in History.

- [Network contributors in History](HISTORY-NETWORK.md) ranks and compares actual retained app traffic without CPU fallback.
- [Save and reopen incidents](HISTORY-INCIDENTS.md) preserves frozen timelines in bounded local files, independently of live monitoring.

- [History period comparison](HISTORY-COMPARISON.md) compares observed resource and process averages before, during and after a selected moment.

- [Release asset reduction](RELEASE-ASSET-REDUCTION.md) bundles the Claude Code plugin with MCP, keeps WinGet material in Actions artifacts and adds direct release download links.

- [Sampling under CPU load](SAMPLING-UNDER-LOAD.md) isolates collection from thread-pool delays and raises only the sampling worker's Windows priority.

- [History window](FLIGHT-RECORDER.md) adds a frozen resource timeline, resource peak navigation, ranked process contributors and coverage-aware process changes.

- [Read-only MCP Usage and lifetime history](MCP-USAGE-AND-LIFETIME-HISTORY.md) adds calendar archive queries, process GPU/thread/handle trends and exact-lifetime retained-history filters.
- [MCP incidents, resource trends and live health](MCP-INCIDENTS-TRENDS-AND-HEALTH.md) adds saved incident and trend queries, live volume latency and thermal observations.

- [Capture information](CAPTURE-INFO.md) limits capture views and reports to 10 apps and five connections per app, preserving the trigger and adding paths and observed period traffic totals.

- [On-demand MCP sampling](MCP-IDLE-SAMPLING.md) starts collectors for live requests, retains them for a 30-second idle grace period, and releases native sampling and traffic subscriptions afterward.

- [Scoped rules, CLI history and calendar Usage](SCOPED-RULES-AND-LONG-TERM-USAGE.md) implements named executable/service thresholds, terminal timeline navigation, and persistent daily/weekly observed totals.

- [CLI reports and MCP investigations](SCRIPTABLE-INVESTIGATIONS.md) adds structured activity reports, service/Usage tools, retrospective server history and consent-based reading of saved desktop reports.

- [Hardware inventory in the CLI and MCP](HARDWARE-CLI-MCP.md) adds a shared structured reader for Info hardware, a CLI report and Hardware tab, and one read-only MCP tool; the [implementation record](HARDWARE-IMPLEMENTATION.md) tracks verification and limitations.

- [Investigation continuity](INVESTIGATION-CONTINUITY.md) extends Services retention, copied capture context, restart history and read-only MCP process traffic.

- [On-demand CLI and MCP updates](TOOL-UPDATES.md) extends separate installers with explicit update commands, per-product signed metadata and portable download guidance.

- [Separate desktop, CLI and MCP installers](SEPARATE-INSTALLERS.md) defines independent product ownership, manual tool updates, optional Codex/Claude Code registration and migration from bundled installations; its [implementation checklist](SEPARATE-INSTALLERS-IMPLEMENTATION.md) tracks verification and remaining native acceptance.

- [MCP server and Claude Code plugin](MCP-SERVER.md) implements read-only diagnostic tools with shared sampling, lifetime-safe process identity, privacy defaults and packaged-client acceptance; its [checklist](MCP-IMPLEMENTATION.md) records verification and the user-waived .NET-free-machine test.
- [MCP audit fixes](MCP-AUDIT-FIXES.md) covers live response consistency, interrupted registration and direct report reads.

- [Complete existing investigation workflows](FEATURE-COMPLETENESS.md) tracks traffic export, network capture attribution, period Usage, history coverage and app navigation.

- [Terminal CLI preview](TERMINAL-CLI.md) adds snapshot reports and four interactive read-only monitoring tabs with Spectre.Console and System.CommandLine, including adaptive resource gauges and shared-scale process history sparklines.
- [CLI distribution](CLI-DISTRIBUTION.md) covers bundled and standalone downloads, installer PATH integration and desktop/CLI update recovery.

- [Diagnostic file logging](DIAGNOSTIC-LOGGING.md) records startup, errors and network-service recovery in bounded local logs.
- [Unit-test verification](UNIT-TEST-IMPROVEMENTS.md) brings every test project into normal verification and separates deterministic and integration runs.
- [Update lifecycle coverage](UPDATE-LIFECYCLE-TESTS.md) exercises downloads, helper handoff, readiness and rollback through controlled OS boundaries.
- [Project coverage](PROJECT-COVERAGE.md) defines the 80% line coverage target, repeatable measurement and native verification limits.

This folder contains the current layout reference, feature design notes and editable application icon sources. Superseded concept images and early CPU-only design records have been removed.

## Current visual reference

[Compact headers](compact-headers-selected.png) is the selected layout reference. It is an illustrative mockup, rather than a screenshot of the running app. Current application screenshots are in [the main README](../../README.md).

## Feature notes

- [Dialog title-bar dividers](DIALOG-TITLE-BAR-DIVIDERS.md) applies the Settings divider across WinMon dialogs.

- [Audit recovery and export range fixes](AUDIT-RECOVERY-AND-EXPORTS.md) preserves rejected saved state and aligns CSV ranges through clock changes.

- [Capture information](CAPTURE-INFO.md) adds richer automatic reports and Copy capture using the existing Processes and Connections Top selections, with app traffic, endpoint details and optional endpoint-pair counters. Its [implementation record](CAPTURE-INFO-IMPLEMENTATION.md) lists verification and remaining native acceptance.

- [Service installation recovery](NETWORK-INSTALLATION-RECOVERY.md) repairs protected incomplete inventories and isolates interrupted removal cleanup from future setup.

- [README and screenshot examples](README-EXAMPLES.md) keeps the overview concise, preserves a detailed user guide and documents realistic, reproducible gallery captures.

- [Feature-oriented Guide](FEATURE-GUIDE.md) organizes in-app help by feature with short instructions and a CPU-spike walkthrough.
- [Guide visuals and Show me](GUIDE-VISUALS.md) adds step badges, button icons, a Charts diagram and links from each topic to its feature.
- [Standalone Guide](STANDALONE-GUIDE.md) gives the in-app guide a title-bar button, an F1 shortcut and a dedicated dialog.

- [Installer network monitoring](INSTALLER-NETWORK-MONITORING.md) adds optional signed service setup during desktop installation.

- [Network reliability diagnostics](NETWORK-RELIABILITY-DIAGNOSTICS.md) fixes premature polling and false/stuck incomplete readings, with bounded coverage and pipe diagnostics.

- [Per-chart preferences](CHART-PREFERENCES.md) remembers resources, time range and control visibility by chart type and adds a Settings reset.

- [Remembered activity tab](ACTIVITY-TAB-PERSISTENCE.md) reopens the last selected tab while preserving the collapsed panel state.

- [Chart resource legend](CHART-RESOURCE-LEGEND.md) moves resource visibility controls from the gauges into a shared, wrapping legend inside the chart.

- [Network traffic units](NETWORK-RATE-UNITS.md) unifies traffic rates as bytes per second while preserving link-speed units and explaining Connections averaging.

- [Connections at minimum width](CONNECTIONS-MINIMUM-WIDTH.md) keeps traffic, history and endpoint counts within the existing minimum window width.

- [Connections monitoring setup strip](CONNECTIONS-MONITORING-SETUP.md) promotes optional traffic monitoring above the connection list.

- [Background traffic in Connections](BACKGROUND-TRAFFIC-VIEW.md) lists the hourly app traffic recorded while WinMon was closed.
- [Connections traffic periods](CONNECTIONS-TRAFFIC-PERIODS.md) adds interval bytes beside live rates and overall totals in the activity tab bar.

- [Services filter persistence](SERVICE-FILTER-PERSISTENCE.md) remembers sorting, status and Workers between launches.

- [Connections header pin count](CONNECTIONS-HEADER-PINS.md) moves the saved-pin count beside Process / PID and removes the two informational footer lines.

- [Automatic network recovery](NETWORK-RECOVERY.md) reconnects interrupted process-network monitoring without elevation and preserves session totals.

- [Connections search clear button](CONNECTIONS-SEARCH-CLEAR.md) matches the Processes and Services search controls.

- [Service pins](SERVICE-PINS.md) moves Workers after search and adds saved service pins above ranked groups.

- [Separate Network settings](NETWORK-SETTINGS.md) gives adapter selection and process-network service controls their own sidebar page, shortening Monitoring.

- [Default history retention](DEFAULT-HISTORY-RETENTION.md) sets new installations to 30 minutes while preserving saved choices.

- [Gauge peak settings](GAUGE-PEAK-SETTINGS.md) adds native-value labels, configurable peak windows and timestamped tooltip details in Full and Compact views.
- [Expanded gauge details](EXPANDED-GAUGE-DETAILS.md) describes the draggable divider, additional readings and automatic sensor rows.

- [Activity tab tooltips](ACTIVITY-TAB-TOOLTIPS.md) gives a quick overview when hovering Processes, Services, Usage or Connections.

- [Collapsible chart section](CHART-COLLAPSE.md), which keeps chart controls visible while giving the plot's space to the activity panel

- [Optional per-process network monitoring](PER-PROCESS-NETWORK.md) proposes ETW collection through a Windows service, with elevation at first enable and ordinary unelevated launches afterward; its [implementation checklist](PER-PROCESS-NETWORK-IMPLEMENTATION.md) records the prototype, service/IPC, signed provisioning, Settings integration and outstanding native acceptance.
- [Administrator network traffic scope](ADMIN-NETWORK-TRAFFIC.md) describes automatic scope selection, pipe authorization and history behavior.

- [App-first Connections and Capture](CONNECTIONS-APP-FIRST.md) adds app ranking, separate receive/send columns, Properties and recorded endpoint/traffic history.
- [Connections display modes](CONNECTIONS-DISPLAY-MODES.md) adds executable grouping, endpoint summaries and activity-header totals.
- [Connections toolbar](CONNECTIONS-TOOLBAR.md) aligns filters with Processes and keeps activity totals on one line.

- [Tabbed Info](TABBED-INFO.md) separates progressive hardware details, a task guide and About/update actions.

- [Connections](CONNECTIONS.md), an ordinary-user, live-only endpoint view grouped by process with executable icons

- [Logical processor charts](LOGICAL-PROCESSORS.md) adds a CPU history grid to the chart selector.

- [Top processes chart](TOP-PROCESSES-CHART.md) stacks the five busiest apps over the chart range.

- [Full-width headers](FULL-WIDTH-HEADERS.md) preserves section header edges when the window is shorter than its content.

- [Monitor position recovery](MONITOR-POSITION-RECOVERY.md), which preserves the chosen monitor across sleep and display reconnection

- [Collapsible activity panel](ACTIVITY-PANEL-COLLAPSE.md), which keeps the tabs and shared Search visible while giving the body’s space to the chart

- [Process file versions](PROCESS-FILE-VERSIONS.md) adds executable versions to Properties and Copy details.
- [Activity row properties](ACTIVITY-ROW-PROPERTIES.md) adds Properties to the Services, Connections, and Usage row menus.

- [Portable process identity](PORTABLE-PROCESS-IDENTITY.md) defines lifetime domains, executable policies and partial observations.

- [Shared monitoring library](SHARED-MONITORING.md) tracks the MonCore extraction for WinMon and future macOS use.

These records describe the individual feature increments and their validation at the time. Use the [main README](../../README.md) for current user-facing behavior and the [developer guide](../DEVELOPMENT.md) for technical notes.

- [Global show shortcut](GLOBAL-SHORTCUT.md)
- [GPU utilization](GPU-UTILIZATION.md)
- [Multiple disk volumes](MULTIPLE-DISKS.md)
- [Activity tab counts](ACTIVITY-COUNTS.md)
- [Shared Activity search](ACTIVITY-SEARCH.md)
- [Process count selector](PROCESS-COUNT.md)
- [Code structure](STRUCTURE.md)
- [Wide resource gauges](WIDE-RESOURCE-GAUGES.md)
- [Gauge styles](GAUGE-STYLES.md), which replaced the wide rails with a choice of seven styles
- [History gauges](HISTORY-GAUGES.md), which chart the peak window inside each gauge tile
- [Gauge corner labels](GAUGE-CORNER-LABELS.md), which show recent peaks above arc gauges
- [Compact gauge view](COMPACT-GAUGES.md)
- [Action drawer](ACTION-DRAWER.md), which moved hiding the action bar onto the bar
- [Activity counts](ACTIVITY-COUNTS.md), which took the old toggle's place in the tab strip
- [Metal theme prototypes](METAL-THEMES.md), which now provide Copper and Gunmetal finishes without changing layout
- [Flat appearance themes](FLAT-THEMES.md), which add Porcelain, Midnight and Evergreen
- [Translucent appearance themes](TRANSLUCENT-THEMES.md), which add Frost and Sapphire
- [Glass variants](GLASS-VARIANTS.md), which replace Glass with Crystal, Slate and Prism
- [Wildberry and Candy themes](WILDBERRY-CANDY-THEMES.md), which add the Bramble and bold Candy concepts
- [Theme chip contrast](CHIP-CONTRAST.md), which covers time-range and process-grouping text across finishes
- [Theme tab and chart readability](THEME-TAB-CHART-READABILITY.md), which improves inactive tab contrast and chart label size
- [Background picture](BACKGROUND-PICTURE.md), which shows one picture behind the window and keeps text and traces readable
- [Combined appearance preview](APPEARANCE-PREVIEW.md), which shows theme, palette and gauge choices together before Save
- [Palette theme variants](PALETTE-THEME-VARIANTS.md), which give nine palettes hand-tuned light or dark sets and add Candy
- [Palette accessibility and pairing](PALETTE-ACCESSIBILITY.md), which tests color-blind separation, keeps darkened yellows gold, merges the neon palettes and pairs Candy and Wildberry with their palettes
- [Copper and Gunmetal palettes](COPPER-GUNMETAL-PALETTES.md), which add palettes made for the two metal themes
- [Theme palette pairing](THEME-PALETTE-PAIRING.md), which pairs every appearance with a palette and follows it until the user picks their own
- [Custom chart palette](CUSTOM-CHART-PALETTE.md), which adds seven editable monitoring colors with automatic contrast adjustment
- [Named chart palettes](NAMED-CHART-PALETTES.md) extends the same tab with a library, editor dialog, import and export.
- [Store sign-in startup](STORE-STARTUP.md), which starts the Store build at sign-in through its MSIX startup task
- [Startup view and network interface settings](STARTUP-VIEW-AND-NETWORK-INTERFACE.md), which add fixed startup view choices and a persistent adapter choice
- [Automatic capture button label](AUTO-CAPTURE-BUTTON.md), which shortens the chart toolbar status while keeping its full accessible description
- [Resource gauge centering](RESOURCE-GAUGE-CENTERING.md), which aligns bowls and values in the full-view columns
- [Units in table values](TABLE-VALUE-UNITS.md), which moves Processes and Services units into cells and keeps Usage consistent
- [Settings dropdown width](SETTINGS-DROPDOWN-WIDTH.md), which limits selectors to half the Settings content row
- [Pause and review](PAUSE-AND-REVIEW.md) brings Live, Paused and Reviewing into one chart toolbar control with a fixed chart window and synchronized activity.
- [Chart toolbar controls](CHART-TOOLBAR-CONTROLS.md), which places Auto after the centered Capture control, narrows the chart type selector and removes the peak legend

Implemented on 2026-10-24; each note ends with what landed and where it departed from the design:

- [Resource chart views](RESOURCE-CHART-VIEWS.md)
- [Keep history across update restarts](UPDATE-RESTART-HISTORY.md)
- [Keep history across normal restarts](NORMAL-RESTART-HISTORY.md)
- [Resource detail tooltips](HOVER-DETAILS.md)
- [Automatic captures](AUTO-CAPTURE.md)
- [Alert-only rules](ALERT-ONLY-RULES.md), which notify without saving a capture and add free space, app exit and service stop conditions
- [Freeze detection](FREEZE-DETECTION.md), which marks apps that stop responding and can capture or alert on them
- [Usage tab](USAGE-TAB.md)
- [Settings sidebar](SETTINGS-LAYOUT.md)
- [CSV export](CSV-EXPORT.md)
- [Action button icons](ACTION-BUTTON-ICONS.md)

- [Connections traffic history](CONNECTIONS-TRAFFIC-HISTORY.md)

## Application icon

[Icon source and generation instructions](icon/README.md) explain how to regenerate the executable and notification-area icon.

The [visual QA record](../design-qa.md) retains dated implementation checks. References there to removed mockups identify historical review inputs.

- [Helpful tooltips](HELPFUL-TOOLTIPS.md) explains Settings and activity filter choices.

- [Temperature history and captures](TEMPERATURE-HISTORY.md): temperature chart, versioned persistence, minute peaks and sensor capture rules.
- [Desktop menus](DESKTOP-MENUS-AND-STRESS-TEST.md) documents the title-bar menu layout and direct History action.
- [Disk Speed Test](DISK-SPEED-TEST.md) documents the standalone benchmark, measurement semantics and chart.

- [Shared MonCore package baseline](SHARED-MONCORE-BASELINE.md) records the canonical packaging workflow and consumer provenance.
