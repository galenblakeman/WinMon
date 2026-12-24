# WinMon Ask AI implementation plan

Add a docked assistant to the full WinMon window. Ship general chat and provider setup first, then let the assistant request a current snapshot and draft an automatic capture rule. The user reviews and enables the rule through WinMon.

Baseline is WinMon 6.2.0 at `33ee9bf3`, WPF on .NET 10 with SDK `10.0.405`. The mockups use sample data. This plan covers the main-window experience. History’s **Explain spike** can reuse the assistant in a later slice, after the main-window flows are stable.

## 1. Docked chat and provider setup

1. Add **Ask AI** beside the existing chart actions in [MainWindow.xaml](../../src/WinMon/MainWindow.xaml). Host a XAML UserControl with the provider selector, conversation, prompt, and Cancel/Stop. Keep the chart and process list visible while the panel is open. Let the window own the dock state and pass the assistant its view state through one update entry point. The control raises user actions. A window-owned chat coordinator handles provider requests and conversation state.
2. Add an **AI** page to [SettingsWindow](../../src/WinMon/Preferences/SettingsWindow.cs) and persist the opt-in, provider, model, and local address through [MonitorPreferences](../../src/WinMon/Preferences/MonitorPreferences.cs) and [PreferenceStore](../../src/WinMon/Preferences/PreferenceStore.cs). Existing preferences should load with AI off. Start with Ollama and LM Studio for local, and OpenAI with a user-supplied key for cloud. Keep the key in a Windows credential store behind a small interface. Verify the chosen credential store in both desktop and Microsoft Store builds, including replacement, removal, and cancellation of a Settings edit.
3. Keep transport code in the WinMon application layer. Use one chat contract and small adapters for differences between providers. Confirm supported model discovery and streaming against the runner versions selected for acceptance. Loopback requests should bypass system proxies and reject redirects. Prefer a downloaded, locally served model and explain that the runner controls inference. A loopback address alone cannot establish that inference stays on the PC. Fix the cloud destination to the selected provider and keep provider errors brief and free of credentials or prompt content.
4. **Load models** calls the model-listing endpoint without incident or conversation data. Chat starts with **Context · None** and uses only the user’s conversation. Support one cancellable request per panel. Keep the conversation in memory, ignore responses from canceled requests, and preserve the draft if the request fails. Changing providers starts a fresh conversation. A disconnect or error leaves the current provider selected and allows an explicit retry.
5. In Compact mode, leave out the Ask AI entry point. Switching to Compact closes the panel and cancels an active request. The user can reopen the conversation in the full window. At narrow full-window widths, size and test the dock against the existing chart and process minimums before choosing its collapse breakpoint.

**Done when** a first-time user can set up either provider, test it, and ask a general question from the full window. Verify local inference offline after model download, cloud inference with a test key, and recovery from an unavailable runner, invalid key, and interrupted response. Verify Settings cancellation and persistence, provider switching, keyboard focus, and the Compact transition. Keep provider contract tests deterministic with fake HTTP responses.

## 2. Pull current readings

1. Build a typed snapshot from [MonitorSession.LatestFull](../../src/MonCore/Monitoring/MonitorSession.cs) on the window’s owner thread. Reuse the current sample and metric validity conventions. Include observation time, freshness, device scope, units, and available aggregate CPU, memory, disk, network, and GPU values. For a paused view, clearly label that the snapshot came from the live session. Show unavailable or stale values explicitly. Capture a bounded copy on demand so this adds no work to every sample.
2. Add **Attach current readings** in the composer and a single read capability the assistant can request. Both paths use the same snapshot builder. The explicit attachment shows its values and applies to the next message only. A model request can obtain one snapshot per turn. WinMon shows when it was read and uses the snapshot as the source for the answer.
3. When a cloud model asks for readings, pause before posting the tool result. Preview the exact snapshot and destination, then continue only after approval. If the user cancels, retain the draft and skip sending the snapshot. Test both manual and model-requested snapshots. Keep process identities, paths, and raw event text outside this initial snapshot.

**Done when** “How busy is my PC right now?” produces a timestamped snapshot without the user attaching it manually. Verify warm-up, stale/partial readings, a paused display, cancellation, and a cloud payload check that proves values are only sent after approval. Confirm that sampling continues during inference.

## 3. Review and enable an automatic capture rule

1. Start with **System CPU**. Accept a typed draft containing the metric, threshold, and duration. Use the same validation as the [Automatic captures editor](../../src/WinMon/Preferences/AutoCaptureSection.cs) and [CaptureRules](../../src/MonCore/Monitoring/CaptureRules.cs). The draft card lists the current rule, editable proposed values, a plain-language trigger, and **Enable rule** and **Discard** actions. An existing System CPU condition is updated in place.
2. Treat the global Automatic captures switch as part of review. [ObserveForCaptures](../../src/WinMon/MainWindow.Captures.cs) gates all conditions on that switch. If it is off, show that turning it on can activate other enabled conditions. With other conditions enabled, route to Automatic captures for the broader change instead of implying that the action affects only CPU. Preserve existing conditions, output folder, cooldown, notification, and disk tracing settings.
3. On **Enable rule**, validate the edited values again and compare the current relevant settings against the reviewed state. If they changed in Preferences, refresh the draft and require another review. Serialize the write with existing Settings saves. Reuse the preferences apply path, or extract the smallest shared mutation needed to save against the current preferences without overwriting concurrent edits. Report success only after persistence and the live rule refresh. The model produces a draft. The WinMon button owns the write.
4. Reuse `CaptureRules` and the desktop capture pipeline for evaluation and incident recording. The draft adds no new sampler, rule engine, or capture pipeline. Display write failures without implying that the rule is enabled and keep the edited values available for retry.

**Done when** “Capture an incident when CPU stays above 90% for 30 seconds” produces a draft and the user can edit, discard, or enable it. Verify invalid ranges, concurrent settings edits, global switch cases, save failure, restart persistence, and an end-to-end capture from synthetic samples. Confirm that the rule appears in Automatic captures and that the normal incident writer produces the expected result.

## Verification and rollout

- Land the three phases as separate reviewable changes. Keep provider calls out of the default verification suite. Use fake streaming responses and fake monitor frames for repeatable assertions. Check the real providers separately with approved test credentials and synthetic telemetry.
- Use `./tools/Verify.ps1 -TestProject WinMon.Tests -TestScope Unit` for focused desktop work and `MonCore.Tests` if shared validation changes. Before declaring each phase done, run full `./tools/Verify.ps1` and `./tools/Verify.ps1 -Store` when Settings changes.
- Run `full` and `compact` smoke modes for the shell and `capture` for the rule phase. Add focused Ask AI scenarios driven by a fake provider and access them through named internal diagnostics. Inspect dark and light PNGs at normal and narrow widths, with keyboard and accessibility checks. Include a compact render showing the existing compact controls.
- Compare WinMon’s normal sampling and UI workload before and after the dock integration. If layout or hot-path changes warrant a benchmark, record the measured results in `docs/PERFORMANCE-HISTORY.md`.
- Localize new UI strings and accessibility names in all nine culture files and regenerate typed resources. Update `README.md`, `docs/APP.md`, and `docs/DEVELOPMENT.md` when the corresponding behavior ships.

## Implementation status

The WPF desktop app supports chat, provider setup, and current readings. The full-window button appears when Ask AI is enabled, and Preferences shows the draft On or Off state in the sidebar. OpenAI and Claude have separate models and opaque credential IDs. The panel uses plain text for its transcript. Settings retains a separate configuration for each provider. The load action sits above a single model picker for every provider. Manual entry temporarily replaces the picker. A refresh preserves the current model even when it is missing from the returned list. With an empty selection, one local result is selected automatically. Available cloud recommendations appear at the top of the list and require explicit selection.

The cloud API key field links to the selected provider’s developer console and tells the user where to paste the new key. Preferences shows the removal checkbox when Windows Credential Manager has a key for the selected provider.

The **WinMon data** menu enables Live performance, App usage, and Hardware Info across tabs. The saved choice gates both the explicit-question path and the read-only tool. A single request can obtain the latest desktop sample and ranked processes, recorded app totals for the desktop session or a supported calendar period, or both. Hardware Info uses WinMon’s existing inventory reader and shares a bounded summary of hardware specifications. Ask AI shows fresh data beneath the answer. Follow-ups can reuse snapshots in the same chat when data access is on. Replies link to the earlier snapshots supplied to the model and show their source and observation time or coverage. Live OpenAI and Claude account verification remains pending.

**Chat history** keeps the 100 most recently updated completed chats and their snapshots locally. The History button opens a dialog sorted by most recent activity. Selecting a row restores the chat in the dock. Each row can be deleted after confirmation, and deleting the open chat resets the dock. Cloud approval applies to the reviewed snapshot and destination within that chat. Continuing with a different cloud provider previews and confirms the prior text and snapshots that would be sent. Fresh WinMon snapshots have their own approval step by default. The provider timeout stays paused during review and starts fresh when the user approves.

**Network Traffic** ranks upload and download separately using the desktop Connections capture and shared app grouping. Current questions use the delayed rate window. Totals use the selected Connections traffic period and include its observed coverage. The snapshot leaves out endpoints and executable paths. Ask AI reports disabled or unavailable readings without starting the collector.

The **History skill** reads retained desktop observations within two minutes of the requested Windows local time. It shows recorded coverage, averages, peaks and available CPU process context. It can use local minute trends and checks the saved background checkpoint and machine trends when desktop history misses the requested time. Background readings show their source and contain computer-wide resource measurements. Cloud history reads use the snapshot approval flow.

The **Process History skill** resolves a rolling window or a local clock interval for one PID or executable. It uses retained detailed samples, groups by process lifetime, and reports observed metric averages and peaks with coverage. Resource-only samples and uncovered intervals leave gaps. The cloud snapshot approval flow applies to the process observations.

Rolling History requests accept `window_minutes` from 1 to 1,440 and end at the time the request is handled. “Last hour” means 60 minutes and “last day” means 24 elapsed hours. The snapshot combines detailed samples with minute peaks to show up to three peaks from different minutes for CPU, memory, GPU, or primary disk activity. It ranks processes from the exact retained peak sample by CPU, working set, GPU, or process-wide I/O. Archive-only peaks show unavailable process details. A clock-time request still selects its original four-minute window.

Coordinated peak questions can use one rolling window for several metrics, such as CPU and disk latency over the last 12 hours. Each metric reads its own retained peaks using the same turn timestamp. Explicitly different windows resolve separately.

CPU and GPU temperature trend questions use the History skill. `AiQuestionRange` resolves rolling and local calendar windows before a read. A range-only follow-up reuses the temperature metric from the preceding conversation. The shared reader combines retained detailed readings and minute trends without counting the same minute twice. It weights the average by recorded time, shows how observed temperature changed across the window, and reports up to three peaks per sensor. The snapshot gives the requested bounds and total missing time, including partially recorded minutes, and lists the largest intervals with no retained readings at minute resolution. Empty windows appear in the conversation with zero recorded coverage so another range can be requested. A temperature question that also mentions utilization, usage, load or busy reads the same device's utilization history alongside the temperature, so a question like "how long does my CPU temperature take to return to baseline after a utilization spike" can line the two up. Before, it read only the temperature, and because directly routed questions send no tools, the model could not fetch utilization itself.

Primary and secondary disk latency use the same range parser and follow-up rules. The disk peak reader preserves process I/O evidence at retained peaks. It reports recorded and missing time using the largest observed duration from any retained source per minute to avoid counting overlapping readings twice.

**App Crashes** reads the last 24 hours through WinMon’s existing crash-event reader. It groups recorded crashes by app and shows counts, the latest crash time, and log coverage in the snapshot approval flow.

**System Health** answers current disk latency and CPU and GPU questions. It uses the fresh CPU sensor reading and the selected GPU adapter’s temperature, fan speed, graphics clock, and reported warning and maximum temperatures from the desktop sample. Adapter temperature limits are labeled separately from WinMon’s default capture reference. Missing readings are shown as unavailable.

**Service Usage** ranks up to five live Windows service hosts by CPU, private memory, or process I/O. CPU is the default for general service usage questions. It uses the latest Services frame and puts each shared host on one row with its combined reading. Cloud requests preview the snapshot for approval.

Local port ownership questions use fresh Connections endpoint tables and join owners by process lifetime. If an owner name is unavailable, WinMon can re-read the table between two system-wide process snapshots. It attaches a name only when both snapshots agree on the lifetime and any endpoint creation time agrees. WinMon answers locally and records the result as snapshot evidence. A later cloud follow-up uses the usual snapshot approval flow.

When a port lookup returns one verified owner, the saved reply retains its PID and start token with the token's clock domain. A direct “What can you tell me about that PID?” follow-up uses that identity to find the same process in the latest full sample. The follow-up is answered locally with WinMon data enabled. A missing identity, stale sample, or reused PID yields a status message.

A question about an app running on this computer searches names in the latest full process sample using the same matching as the Processes tab. The local answer shows the matching process count and up to five processes, ordered by observed CPU and then working set.

Standalone disk capacity questions, including “Do I need more disk space?”, read local fixed drives on demand and answer directly from their free and total bytes. The snapshot shows unavailable readings and flags drives at 90% used or more. The same read is available in the model’s `disk_capacity` scope for questions needing several kinds of evidence.

The `memory_pressure` and `gpu_memory` scopes read the current resource sample. Memory pressure includes available RAM, commit and paging. GPU memory includes the sampled adapter and engine with dedicated and shared usage. Process history describes GPU memory for one adapter, the one where the process held the most. These three scopes use the same cloud approval mode as other skills.

Questions about which services to disable route to the same service-host snapshot. A short confirmation such as “proceed” resumes that question if the preceding reply used no WinMon data. The answer guidance explains the limits of using a usage snapshot to assess whether a service is safe to disable.

Process usage questions can use direct routing to the live process ranking without model tool support. With data access on, a short confirmation such as “Proceed” can resume the immediately preceding process usage question when the previous reply used no WinMon data.

A general performance check can send live readings and system health together. A short “recent 24” reply to that question reads completed minute trends, retained app totals and application crash records for the rolling day. The trend summary uses the source with more recorded minutes and shows its coverage. Both paths use the selected data and cloud approval mode.

WinMon retries a tool-free Ollama request without streaming when the stream fails before delivering answer text. For a performance overview, WinMon collects the readings before requesting an analysis. Across providers, an unsupported reply or a promise to run a tool with no results leaves any collected snapshot available under **WinMon data used**. If the turn collected no data, WinMon keeps the question editable and shows how to retry or change models.

App usage interprets “over last day” as a rolling 24-hour window and “last 12 hours” as a rolling 12-hour window, both ending at the latest completed minute. WinMon checkpoints minute totals built from timestamped Usage samples and restores them on restart. The snapshot states the resolved window and totals the recorded duration from the selected minutes. Range-only follow-ups keep the ranking metric. Calendar dates use the daily archive.

Ask AI reads up to four skill requests from a single model response. WinMon validates the batch, reads each result locally, and presents one approval preview for fresh cloud data. The provider receives each result with its original call ID, and can then answer or [request another round](#multi-step-reads).

**Capture rule drafting** supports system CPU, CPU and GPU temperatures, primary disk latency, commit utilization, paging reads, and named-app CPU. The draft card shows the current rule and lets the user edit the threshold and duration. Named-app drafts match the executable from the user's question and preserve other app rules. A fresh review is required after capture settings change. If enabling Automatic captures could start other rules, WinMon opens Preferences with the edited values staged for review.

The divider resizes the panel by mouse or keyboard. WinMon saves the preferred width in Preferences.

Dock resizing uses the dashboard's narrow-width layout. The meters keep their selected style, secondary readings, and order as the available dashboard width changes.

The dock stays beside the dashboard at all widths. With Ask AI open, the dashboard has a 600-DIP minimum, and the panel and divider need another 280 DIPs. Opening Ask AI raises the window minimum to 880 DIPs, and mouse and keyboard divider resizing preserve the docked dashboard minimum. Narrowing the window temporarily reduces the panel width and retains the preferred width. The header can wrap when it needs more room. The Ask and Stop buttons align with the right edge of the prompt.

The panel header holds **New chat** and **Close** beside the title. The provider is selected in Preferences, and the panel shows setup problems in its status area.

The diagnostic follow-up added slowdown checks and **Explain spike** for Detailed history, including saved incidents opened there. It starts with the active History selection and uses bounded observations around it. For a past chat question with no detailed samples, it uses the existing History fallback. Network reliability reads retained desktop probes and preserves coverage while replacing target addresses with numbered labels.

App usage can look up a named executable or display name before ranking. An unsupported or mismatched usage period prompts for clarification. Named app failure summaries use the recorded crash and hang signatures, while general crash rankings still count crashes. Explicit compound prompts can reuse a shared verb to select multiple skills. These changes use the existing data menu, provider-specific cloud approval and snapshot history.

Historical health questions now use the recorded History lookup, and TCP listener questions filter the local endpoint table by listening state. Connection tests display results for the current address or credentials. Chat history validation accepts WinMon snapshots on assistant replies.

The Ask AI footer now uses one **WinMon data** menu. It applies the chosen mode immediately and saves it per provider across chats and restarts. **Review every time** pauses on fresh cloud snapshots. **Auto-approve** covers all fresh snapshots, including detailed and mixed requests. Cross-provider transcript sharing keeps its own review. Local providers offer **Off** and **On-device**. Saved replies retain the destination of automatically approved snapshots.

The transcript review follow-up rendered common Markdown with WPF text and put reply text on solid theme surfaces. It improved composer and scrollbar contrast, added an empty composer cue, named the destination of automatic sends in the footer, and added Retry to the history load error. App usage guidance asks the model to label a partial ranking with the recorded period.

The history dialog groups saved chats by their local update date. Its list scrolls by pixel rather than by group so every chat remains reachable even when a single day's entries overflow the viewport. Rows open by click or Enter and display up to two lines of the question above the provider and local time. The trash button keeps the existing confirmation before deleting the chat and its snapshots.

Preferences shows a localized setup link and hint below the provider picker for Ollama and LM Studio. Each link opens the provider’s homepage in the default browser. The [WinMon App guide](../APP.md#ask-ai) covers downloading the Windows app and a model, starting the local runner, and testing the connection in WinMon.
### Saved incident evidence and targeted lookups

Explain spike includes the existing Detailed History comparison and the opened recording’s event and volume trace evidence. The projection omits raw event messages, process IDs and paths. Trace counts and coverage describe the trace’s own observation window.

The History tool supports one explicitly bounded local interval or one rolling interval per call, with separate calls for requested metrics. App traffic and service reads accept a name and use the existing grouped traffic and host measurements. Startup reads the existing inventory and opening-window load snapshot. It matches locally by executable path and formats only names, state, CPU time, I/O and observed coverage for the model.

### Footer suggestions

The footer centers **Suggestions** next to a compact provider data switch. Cloud modes display **Off**, **Review**, and **Auto**. Local modes display **Off** and **On**, with **On-device** in the menu. The menu and tooltip retain the full policy and provider details.

The flyout opens with common questions, four topic groups, and a full prompt list. It inserts the editable question and keeps sending as a separate action. Replacing an existing draft requires confirmation. The catalog fills app, port, date, time, and capture defaults, and selects the first value to edit. Contextual follow-ups appear alongside the standalone questions when their port owner or earlier readings are available. History suggestions include a slowdown at a chosen time, a choppy video call, the last capture trigger, weekly paging, commit and GPU charts, and RAM, temperature and disk latency charts. Live suggestions include the top memory and GPU processes and GPU temperature. Labels state the period a prompt covers. While WinMon data is off, the flyout shows a notice above the prompts because the provider receives no readings. The capture group includes drafts for GPU temperature, memory pressure, paging reads, and CPU for a named app. Category changes happen within the same flyout to keep navigation inside the dock.

**Inspect selection** uses the active tab and reads the same selected row shown by its action drawer. App selections can also prefill the app-specific suggestions. A connection app row uses per-app traffic, while a row with one identifiable local protocol and port uses the direct port-owner read. A selected service host uses its PID, with resource measurements attributed to the host. Startup entry inspection filters the inventory before ranking and includes disabled matches. Tab overviews reuse the existing skills when there is no usable selection.

The row menus in Processes, Services, Connections, Usage, and Startup Apps prepend **Ask AI** and a separator when the feature is enabled. The menu captures its row's prompt before results can refresh. Clicking the item opens the panel and uses the same highlighting and draft replacement flow as Suggestions. The item is temporarily disabled during a request or capture-rule review.

### Token usage

The Ask AI reply card shows a collapsed token count below its evidence. Expanding it reveals input and output tokens and the number of model requests. The chat total sits above the prompt and is reconstructed from the saved replies. WinMon marks partial totals as reported usage and shows whether a new reply used no model or came back without usage data. The chat total covers replies in the transcript.

**Show token usage** appears next to **Enable Ask AI** and defaults to off when no choice has been saved. The preference controls both displays across providers. Saving a change refreshes the open transcript and keeps an active request running. WinMon still saves reported counts with new replies while the display is hidden.

### Saved incident search and comparison

Ask AI searches the same retained capture folder as History and gives each result an ID tied to the saved file version. A single-ID analysis uses the recorded selection and the same evidence format as **Explain spike**. Comparisons accept two IDs or use the newest matches. They use the same resource summary calculation as MCP. When the recordings have different triggers or saved metrics, or one recording lacks the selected metric, Ask AI lists their common measurements locally and retains the pair for a metric-only follow-up. Incident analysis and comparisons use the existing data approval flow.

### Bounded recording

The desktop recognizes a request such as “Record the next 60 seconds” locally. It requires WinMon data access and an explicit **Start recording** click in every data mode. A monotonic timer ends the 1–300 second window even if sampling stalls. The recorder retains live observations timestamped within that window and aligns any available per-app traffic to its exact sample. It preserves gaps, drops endpoint flows, and uses the CPU peak as the initial selection when available. Windows event and disk trace coverage remain unavailable in these recordings.

The recording confirmation stores the incident ID with the saved chat message. Its **Analyze incident** action submits the saved ID through the ordinary incident analysis and data approval flow.

The command landed in Ask AI, the Capture suggestions and the quick picks at the top of the flyout. It writes an ordinary incident bundle atomically to the configured capture folder and returns the same ID as saved incident search. Cancellation during collection and windows without readings leave no incident.

### Slowdown correlation

One slowdown snapshot aligns resource pressure, ICMP probe attempts, and per-app counter changes to the selected time window. Each source reports its own observed coverage. Saved incidents supply their own evidence. The existing review flow handles the combined snapshot.

### Reply and review safeguards

Review mode previews a chat that contains a reply WinMon wrote from local incident or history data, even when the provider has not changed. Damaged background archives and saved chat files are skipped so the rest of the request or chat list still works. Replies that a provider or WinMon cuts short say so, and streaming leaves the transcript in place after the reader scrolls up.

Live questions that name the network together with CPU, memory, disk or GPU collect every named ranking. Network drives, adapters and service accounts no longer route to app traffic.

Claude tool continuations originally offered only the skills already called and put answer guidance in the system text. Both changed the prompt ahead of Claude's thinking. Continuations now repeat the original system text and tools, replay the complete assistant turn, and place the guidance after the tool results.

### Question routing tests

`AiQuestionRoutingTests` lists realistic questions with the reads that `AiDataIntent.IdentifyRequests` starts for each one, split by whether [cloud providers route them the same way](#cloud-models-choose-the-readings). It covers every directly routed skill, combined questions, time ranges, general questions and near misses. An empty result sends the question to the model, which can still request a read. Each skill's own fixture keeps its wording variants and range checks.

Writing the table exposed questions that started the wrong read, and these now route correctly. A frozen computer or video call checks for a slowdown instead of searching crashes for an app named “my PC”. Network drives, shares and printers, Internet Explorer and Bluetooth no longer read network probes. Instructions, definitions and buying advice collect nothing. A live or recorded app ranking that names several resources reads each one, and app questions about “data” rank network traffic.

### Multi-step reads

A model that requests data can use up to three rounds of reads for a question, so it can find a CPU spike in History and then check which process caused it. A question can make eight reads in total. That allows a full first round of four and as many follow-up reads, and it bounds how many snapshots one question can send or ask the user to review. Calls past the limit are answered with a note instead of a reading.

Each round goes through the same read-only skills. Review mode groups a round's new snapshots into one approval. Auto-approve also requires approval for later rounds after the model has seen a WinMon reading, since that reading may contain untrusted labels that influence its next request. Declining ends the question without another request. The two-minute work budget covers the rounds together and starts again after an approval, as it did before. Stop cancels the current round, whether it is reading, waiting for approval or waiting for the provider.

A local model's first round still resolves its time range from the question. A later round can also use a past time from the model for History, or a process the question did not name within the question's period. If a later read has no supported period, the model receives the clarification text, so the readings already collected still get an answer.

After the last round, OpenAI and local providers receive no tools. Claude receives the same tools with `tool_choice` set to `none`, because removing them would invalidate its thinking. Every Claude request repeats the original system text and tools and replays each earlier assistant turn. The guidance after a round's results is built only from that round, so it never changes once sent.

A read the tool refuses, such as an unknown scope or an argument that scope does not take, no longer ends the question. Before, one refused call threw away the whole reply, which showed as "did not return a usable answer" after a useful first round. Now the model receives a short refusal naming the scope as that call's result, and the call counts toward the eight-read limit. OpenAI and local providers get the model's own arguments replayed unchanged. Claude's replay already used the raw turn. A refused call is traced as a warning with its scope but not its arguments. A call after the last round still fails, because no later round could correct it.

A broad question can lead a model to request more than four reads at once. The streaming parser used to fail the whole reply on the fifth call, which showed as "did not return a usable answer" before anything was read. It now accepts up to 16 calls in one response. The round reads the first four, and the others get a note that WinMon reads at most four at a time and they can be requested again. After the last round or the eighth read, they get the read-limit note instead.

History calls also accept the variants models most often send. `local_time` can come with `metric`, which point-in-time reads already used for temperature, latency and other rolling metrics. Times may include seconds or use a space instead of `T`. When `start` and `end` are present, a `local_time`, `window_minutes` or `history_interval` sent with them is ignored. A history call that is still refused gets a reply listing the periods history takes, instead of the generic refusal. Questions like "yesterday at this time" or "just before the last spike" lead to these calls, and before the refusal fix any one of them ended the answer.

`process_history` now accepts any process name, not only one ending in `.exe`. Some processes, such as `vmmem` for the WSL or Hyper-V virtual machine, have no executable file, so the model had no valid name to send. Names are matched the same way as before, ignoring `.exe`. A name containing a path separator or colon is still refused.

If a later request fails or returns nothing usable, the reply keeps the readings collected so far. The status line gives the reason for a connection, limit or key problem. A saved reply combines the snapshots, labels, charts and token usage from every round.

### Cloud models choose the readings

Keyword routing guesses at what an open question needs. “Why did my PC freeze?” always read the last 30 seconds, and the direct path sends no tools, so the model could not look further. For OpenAI and Claude, WinMon now routes a question directly only when `AiDataIntent.IsPlainDataRequest` understands every word of it as a resource, period, ranking or app subject. The model chooses the rest through `read_winmon_data` and can take follow-up rounds.

Some requests stay direct for every provider. Port owners, live app details, disk capacity, recording and capture drafts are answered or prepared on the device. Saved incident searches, service host PIDs and named startup entries have no equivalent in the tool. Follow-ups that WinMon expands from the previous question, such as “last 7 days”, and **Explain spike** are already exact.

Local providers keep the full keyword routing, since small models may not call tools.

**Time periods.** The English parser returned nothing or a default period when a cloud model picked the skill for a question in another language. German “crashed yesterday” read the last 24 hours, and “last hour” in History was refused. The cloud tool therefore has `start` and `end` in local time for History, Process History, App Crashes, Network Reliability, Slowdown and network totals. The question carries the local weekday, date and time once, only when the tool is offered, and it is not saved with the chat. The alternative was relative values such as “yesterday 14:00”, which would not send the date but cannot express “last Monday”.

WinMon validates each period. It must have started in the past and fall within the seven days of retained history. Slowdown accepts up to a day, and network totals must end now and cover 1 to 30 minutes. An unusable period falls back to an English one in the question. Otherwise the model receives the clarification text and can correct the call. The snapshot states the period that was read, so Review mode shows it before anything is sent. App usage keeps `usage_period` and `usage_date`, which already work in any language.

### Second disk activity

“Compare disk activity between C: and D:” got only half an answer. History's `io` metric reads the primary disk's active time, and the only second-disk metric was `secondary_disk_latency`. WinMon already records the second disk's active time in samples and in the trend archive (`SecondaryDiskActive`), so only the Ask AI side was missing.

`secondary_io` is a history metric for the second disk's active time. It uses `CaptureMetric.SecondaryDisk` and works like `io`: rolling and interval peaks name the disk, list the processes with the most I/O at each peak, and note that process I/O is process-wide. The tool description now says `io` is the primary disk and tells the model to read both metrics to compare disks. The summary for a point in time and the 24-hour trend summary also list the second disk when one is present.

What landed matches this design. Local question routing still maps "disk" to the primary disk only; a model that calls tools can read either. Neither disk activity metric has a reply chart.

### Spike spans and follow-up tweaks

Rolling peaks listed the three highest minutes, so "the five highest CPU spikes… including duration" could not be answered, and two adjacent minutes of one spike counted as two peaks. Rolling peaks now list up to five separate spikes. Each grows from a local peak through adjacent recorded minutes at or above halfway between the window's median minute peak and that spike's peak, so its span reads as how long the resource stayed high. A gap, a device change or a segment break ends a span. A lower minute next to a higher one is a shoulder of that spike, not a spike of its own. Spans are at minute resolution because rolling peaks come from minute buckets.

Other tweaks in the same change:

- **Suggestions** offer the newer reads: ports an app uses, an app's signature, System log events, comparing disk activity, and the saved capture rules. Each suggestion has a fixed English sentence that routes without a model, so local models can answer them too.
- **Local routing** reads "second disk" or "secondary disk" as `secondary_io` in history questions. Live rankings have no per-disk metric, so there it still ranks process I/O.
- **Planned restarts.** The System log query adds User32 1074, which Windows logs when a user or program such as Windows Update starts a restart or shutdown. `system_events` lists them as planned, next to unexpected shutdowns. Saved incidents and the flight recorder read the same list. As before, event messages, which name the account and program, are never sent to the provider.
- **Disk activity charts.** `io` and `secondary_io` history can plot a reply chart of each disk's active time, labelled by disk.
- **Port owner follow-ups.** When the model calls `port_owner`, the saved reply keeps the owner's process reference, as the fixed-sentence lookup already did, so "that PID" follow-ups and the follow-up suggestion work after a model lookup.

What landed matches this design. The spike threshold is relative to the window, so a window that is busy throughout reports long spans; the guidance tells the model how the span is defined.

### Averages and full rankings in answers

Models called one of the listed CPU spikes the average. The history guidance asked for a time-weighted average for temperature, was sent for every metric, and rolling peaks carried neither an average nor a peak label.

Rolling peaks now start with the metric's time-weighted average and highest peak, and each spike's value is labelled as a peak. The average uses the same minute records as the coverage line. It is left out when the window covers more than one device. When a spike has no process readings, the heading says so on the same line. The guidance allows an average only when the reading labels one. Network traffic guidance asks for every supplied row unless the question asks only for the leader, and app rankings are to keep the order given.

What landed matches this design. A small model can still credit a later spike's process to the highest peak, and does not always list every network row.

### Open ports for a named app

“What ports is Codex listening on?” went to the model, which had no skill that returns endpoints. Port lookup works only from a port number, and Live performance ranks processes without their sockets, so the model answered from a general snapshot.

`app_ports` takes an app name or executable, or a PID for follow-ups such as “How many connections does that process have open?”. WinMon matches running processes the same way Processes search does, reads the endpoint table once, and keeps rows whose PID and start time match. It lists listening TCP ports and bound UDP ports with their PIDs, up to 20, then counts the app's other TCP connections by state. Like port lookup, the snapshot carries no addresses or paths. The model chooses this read, so there is no direct route and no localized suggestion yet.

What landed matches this design. The read takes a fresh endpoint table rather than the latest Connections capture, so the answer does not depend on whether that capture is recent.

### Port owners and named processes for the model

Port owner lookups and live details for a named app were answered only when the question matched a fixed English sentence. Other phrasings went to the model, which could not run either read. Live performance returns only the top five processes, so an idle app such as Codex did not appear.

`port_owner` takes a port and runs the same `AiPortLookup` read as the direct path, including the owner refresh, for TCP and UDP. `process_details` takes an app name or executable, matched like Processes search, or a PID. A name lists up to five matching processes with CPU, memory and I/O. A PID gives the detailed readout from the port-owner follow-up: CPU, GPU, memory, I/O, threads, handles and start time. The direct routes are unchanged, so local models keep answering the fixed sentences.

What landed matches this design. A tool read does not save the owner's identity for a later “that PID” follow-up; the model can pass the PID itself.

### Parent processes

“Are there any orphaned dotnet, MSBuild, or testhost processes?” went to the model, but no read gave it a process's parent, so it could only guess. `process_details` now adds the parent to each process, by name and PID, or the parent PID marked as no longer running. Every sample records each process's parent PID, and `LatestFull` lists every running process, so a parent PID that is missing from it has exited. A PID held by a process that started after the child has been reused, so it also counts as exited. A compacted sample may have dropped an idle parent, so the parent shows as unavailable there instead. The guidance tells the model that a process whose parent is no longer running is orphaned.

What landed matches this design.

### Process signatures for the model

“Is this process legit?” is a common question, and the Properties dialog already verifies a process's executable signature, but the model could not ask for it.

`process_signature` takes an app name or PID, matched like `process_details`, and checks up to five processes on a worker thread. `WindowsProcessDetailsReader.ReadSignature` opens the process, confirms its start time, and verifies the image with the same cached check as Properties. Unlike `Read`, it does not read the command line or account. The model receives the process name, PID and the Properties wording: signed by a publisher, not signed, signature invalid, or unavailable. The file path is never sent. The guidance says a valid signature does not prove an app is safe, and a missing one does not prove it is malware.

What landed matches this design. Process matching moved to `AiSkillData.MatchProcesses`, shared with `app_ports`.

### Saved capture rules for the model

The model could draft a capture rule but not read the rules already saved, so “what capture rules do I have?” had no answer, and a draft could duplicate an existing rule unnoticed.

`capture_rules` takes only a scope. It reads the saved `AutoCapturePreferences`, normalized as Preferences shows them, and sends the on/off switch, the cooldown, each enabled rule in the capture report wording, and a count of disabled rules. Disk names come from the latest sample. App and service targets are included, because the user typed them and other skills already send app names. Network probe targets are left out, like endpoint addresses elsewhere, and so is the reports folder. Changing a rule still goes through the reviewed draft.

What landed matches this design. The capture report wording moved into `CaptureReportText.Rule(CaptureRuleSetting, ResourceSample)` so a saved rule and a fired rule read the same.

### Windows System log events

The model could see application crashes but not the System log, so “why did my PC restart?” or “any disk errors this week?” had no evidence behind them. `WindowsHistoryEventReader` already read a curated set of System events for saved incidents: service crashes, resource exhaustion, disk, Ntfs, display driver resets, WHEA, firmware CPU limits, Windows Update, and storage resets (event 129 from any provider).

`system_events` reads only the System log through `WindowsHistoryEventReader.ReadSystem`, which skips event messages because they can hold device paths, user names and machine names. `AiSystemEvents` sorts events into ten categories and sends a count and the latest time for each, most serious first. Ntfs 98 counts only as a warning or error, because Windows also logs it for a healthy volume. Update installs (19) and failures (20) are separate, and installation starts (43) are dropped. The period follows the App Crashes rules: the last 24 hours by default, a calendar day, or `start` and `end` within the last seven days. As with crashes, the 250-event cap keeps the newest records and marks coverage partial.

Kernel-Power 41 and EventLog 6008 were added to the shared selectors, so saved incidents and the flight recorder now show unexpected shutdowns too.

What landed matches this design. Without messages, the snapshot cannot name the service that stopped or the disk that reported an error; the guidance tells the model not to guess them.

### Retry

**Retry** appears under the latest reply when the provider cut it off or WinMon saved readings without analysis. It also appears beside the status message after a failed request, including a failed capture rule draft. A stopped reply has no Retry, because the prompt still holds the question.

A retry sends the earlier chat, the question and the readings already collected for it. The model is told when WinMon collected them and receives no tools, so old and new readings are not mixed in one answer. The reply shows the same collection time under **WinMon data used**. A question that collected nothing runs again from the start.

The earlier reply leaves the chat only when a complete answer arrives. An answer that is cut off again replaces readings without analysis, but not another cut-off answer. The reply's token count includes the requests of the reply it replaced.

The same provider can receive its approved readings again without another review. A different cloud provider always gets the existing review with the readings in it. Auto mode does not skip that review, because it covers fresh readings rather than ones collected for another provider. With WinMon data off, a question that has readings cannot be retried.

A failed question and its readings stay in memory until the next question, another chat or exit. Charts that the model never chose are not kept with a saved reply, so a later retry can only show the ones that were.

### Claude prompt caching

Every round of a question repeats WinMon's tool definitions and system text. They come to about 8,900 characters, or roughly 2,200 to 3,000 tokens. That is above the 512-token minimum for Claude Haiku 5.5, which WinMon recommends. Anthropic charges 1.25 times the input price to write a five-minute cache entry and 0.1 times to read it on Haiku 5.5, or 0.05 times on Opus 5.5.

These estimates compare captured requests with and without caching, starting from an empty cache. They use 3 to 4 characters per token and have not been checked against a live response.

| Question | Requests | Input cost saved, Haiku 5.5 | Saved per 1,000 questions, Haiku 5.5 | Opus 5.5 |
| --- | ---: | ---: | ---: | ---: |
| No reads, no follow-up within five minutes | 1 | about 25% more | costs about $0.06–0.07 | costs about $2–3 |
| One round of reads | 2 | 29% | $0.15–0.19 | $6–8 |
| Three rounds of reads | 4 | 49% | $0.55–0.73 | $23–31 |

A follow-up within five minutes also reads the first request from the cache, which raises the input saving to about 81% and 72%. Output is not discounted. A review that stays open for more than five minutes loses the cache, and the next request writes it again. On Haiku 5.5 the amounts are small, but the same mark saves more on larger models, and it is one property on the request.

The mark sits at the end of the system text. Caching the whole conversation would save no more, because the last request changes `tool_choice` and that discards cached messages. It would also put questions and readings in the cache. Requests without tools are not marked, because they are sent once. Models with a higher minimum, such as Claude Haiku 4.5 at 4,096 tokens, ignore the mark at no charge.

### Next-step buttons

A reply based on WinMon data offers up to two buttons, in this order: open the time in History, show the process, draft a capture rule. A past peak with a known process uses the first two. A live CPU ranking has no past time, so it offers the process and an app CPU rule. A temperature, disk latency, commit or paging peak has no leading process, so it offers the time and a rule.

Each skill records what stood out while it writes its snapshot: the highest reading, the reading furthest over its slowdown reference, the top app or the latest crash. This `AiLead` is saved with the chat and is never sent. The model's text is never searched, so a reply cannot point a button at a different process or value. When a question reads several skills, the last one wins because it is usually the closer look. Hardware, capacity, health and network reliability snapshots have no lead.

The buttons only navigate or fill in the prompt. Show in Processes selects the app without the filter changes that the Usage and Network links make, because those filters are saved settings. The selection bar names the app even when a filter hides its row. A capture rule uses the same prompt and default threshold as the Capture suggestions, and still goes through the draft review.

WinMon checks the targets when it shows a reply, after every live sample and again on click. History needs a sample within five seconds of the time, or a retained trend minute from the app's own archive. Times that only background collection recorded have no button. Processes needs the app to be running, or present in the sample at that time. Remaining buttons stay in place when another disappears, so keyboard focus is not lost.

### Following a next step on request

A question that asks WinMon to show something in Processes or History, such as "Show me vmmem in Processes" or "Take me to the largest CPU spike in History", gets its usual reply, and then WinMon follows that reply's button for the named tab. `AiNavigationRequest` recognizes the request only when it starts with show, open, take me to, go to, jump to, navigate to, bring up or find, and ends by naming the tab. The button's target comes from WinMon's readings, never from the model's text, so following it is as safe as a click. A Processes jump also needs the question to name the app the button shows, because that app is whatever stood out in the last reading and can differ from the one asked about. Nothing moves when the reply has no button for that tab, when the request failed, or when a new chat started meanwhile. The reply and its button stay in the transcript. Other languages are recognized when the question uses the button's own wording, such as "vmmem in Prozessen anzeigen" or "プロセスでvmmemを表示"; freer phrasings in those languages get the button without the jump.

Reads about one named app (`process_details`, `app_ports`, `process_signature` and `port_owner`) now record that app as the reply's lead when exactly one app matches, so the reply offers Show in Processes for it and a request to show it can jump. Before, only the live ranking set a process lead, so a lookup of a quiet app had no button.

A refused call for `process_history`, `app_crashes`, `system_events`, `slowdown`, `network_reliability` or `network_traffic` now says how to send a period, like the refused history reply does, instead of the generic refusal.

`sample_performance` takes an app name as well as a PID. WinMon resolves the name to running processes when the watch starts and follows only those processes.

A local model's first call no longer fails for carrying a `usage_period` the read does not take, when the question itself gives a usable period. See the [small model plan](ASK-AI-SMALL-MODEL.md#stray-period-arguments-2026-12-23). Local models also get their own refusals for these reads, without the `start` and `end` fields they are not offered.

### Directly routed questions

Questions that WinMon routes directly still collect their readings first and send one request without tools. This keeps local models without reliable tool calling working, and means those questions do not take follow-up rounds.

Suggestion and selection prompts fill the question box in WinMon’s current display language. WinMon uses the matching English template internally to route the request, carrying over any edited field values. The localized question is kept in the conversation.
