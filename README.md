# WinMon

**Find out what’s slowing down your Windows PC.**

WinMon is a free, open-source Windows resource monitor. See CPU, memory, disk, network and GPU activity on one timeline, then look back at a spike to see which apps and services were active.

[**Download WinMon 6.4.5**](https://github.com/galenblakeman/WinMon/releases/tag/v6.4.5) · [See it in action](docs/example/README.md) · [WinMon App guide](docs/APP.md) · [All guides](docs/USER-GUIDE.md)

**Windows x64 · Signed installer or portable ZIP · No separate .NET installation**

![WinMon dashboard showing live resource gauges, an activity spike and ranked processes](docs/example/example_individual.png)

## Other platforms

[MacMon for macOS](https://github.com/galenblakeman/MacMon) · [LnxMon for Linux](https://github.com/galenblakeman/LnxMon)

## New in 6.4.5

- **Investigate with Ask AI.** Plot up to seven days of retained resource readings, look up recorded app activity, and search or compare saved incidents. Record the next 1–300 seconds with an explicit start confirmation, then analyze the saved incident from the chat. Replies can link back to History or Processes, draft a capture rule, or retry an incomplete answer. [Try these Ask AI workflows](docs/example/README.md#chart-recorded-readings-with-ask-ai)
- **Choose a local or cloud model.** Ask AI supports Ollama, LM Studio, Jan, Unsloth Desktop, llama.cpp, OpenAI, and Claude. For open-ended questions, OpenAI and Claude can request readings in up to three rounds. The default cloud mode previews each round before sending fresh WinMon readings. [Set up Ask AI](docs/APP.md#ask-ai)
- **Watch one app or service.** Open a resizable **Pop-out Monitor** for a process, executable group, or service and keep it above other windows. The dashboard also fits narrower windows, and activity tabs organize secondary actions under **More**. [Try Pop-out Monitor](docs/example/README.md#watch-one-app-in-a-pop-out-monitor)
- **Restore missing background readings.** Background collection setup grants its service account access to performance counters. Use **Repair** in Background collection if an older setup is missing primary-disk latency or paging readings. [Background collection](docs/APP.md#background-collection)

## Background collection

Record machine resource history while WinMon is closed with optional background collection, then reopen WinMon to fill recent chart gaps and review seven-day trends. [Try background history](docs/example/README.md#review-activity-while-winmon-was-closed) · [Setup and limits](docs/APP.md#background-collection).

Resource collection continues when optional service or connection enumeration stalls. Those details may briefly be unavailable under load; late observations are discarded rather than attached to newer readings. Repeated sampling restarts do not accumulate blocked queries. Sleep and other unmeasured intervals still appear as gaps.

## Live monitoring and history

Right-click a process, an executable group in **Grouped** Processes or **Usage**, or an individual service and choose **Pop-out Monitor**. The resizable window shows color-coded current readings with peaks for the selected 2-, 10-, or 30-minute chart range. Status messages appear alongside the target details when needed, and the GPU summary shows the adapter name rather than the engine. The chart has independently scaled CPU and GPU lanes, a Network lane, and a Process I/O lane with solid Read and dashed Write lines on the same rate scale. **Pause view** holds the chart and its peaks while current readings stay live. Select **Always on top** to keep the monitor visible over other windows. Reopening the same target brings its window forward.

For a selected process or executable group, the Processes action bar’s **More** menu also offers **Pop-out Monitor** and, when enabled, **Ask AI** to prefill a question about the executable.

The **More** menus on Services, Connections, Usage, and Startup Apps offer additional actions. Services includes **Start**, **Stop**, **Restart**, process navigation, history, pop-out monitoring, and capture rules where supported. Connections includes **Show in Processes** and traffic history. Usage includes **Open File Location**, process navigation, and pop-out monitoring. Startup Apps includes **Change in Windows**, which opens Windows Startup settings even without a selection. All four menus offer **Ask AI** for the selected item when enabled.

CPU also shows current thread and handle counts. GPU identifies the busiest engine and its adapter when available. The Memory readout shows private committed bytes and their percentage of the system commit limit, with the full limit label in the tooltip. For a single process, **In RAM** also shows its resident working set. The Disk readout uses the target's process read and write rates across files, network, and devices. History restored from a restart checkpoint shows combined I/O. The optional process traffic collector provides receive and send rates across adapters, each with its own peak. Shared service hosts have no individual service utilization.

- **Explore your PC with a guide.** Choose **Help → Guided tour → Start with the basics**, or jump to Gauges, Charts, History, Automatic captures, or Activity tables. The guide starts playing and highlights the real controls. Select **Pause tour** to proceed manually or turn on **Read aloud** to hear the instructions.
- **See what’s using your PC now.** Rank processes by resource use, pin apps you want to follow, and see which apps have open connections. Optional per-app traffic monitoring adds live send and receive rates. All-process rates warm up when an elevated WinMon session first widens collection to other Windows accounts.
- **Review registered startup apps.** The Startup tab lists Run entries and Startup folders (excluding desktop.ini), shows executable description and publisher metadata when available, and offers Refresh in a subheader and Properties and Copy details from the action bar or row menu. Search and a Status filter (All, Enabled, Disabled, Unknown) narrow the list together; the filter choice is restored when WinMon reopens. The subheader counts matching entries by enabled, disabled and unknown state, and marks the count partial if a Startup location could not be read. Rows use the same selection and keyboard focus treatment as the other activity lists. The Status column shows Enabled or Disabled when WinMon recognizes Windows' startup approval record; unfamiliar records show Unknown. **Change in Windows** opens Windows Startup settings, where you can change the state; return to WinMon to refresh it. Search includes names and publishers. Every matching entry is shown in alphabetical order. WinMon records each exactly matched app's CPU time and process I/O during its first two minutes. Earlier sign-in activity and per-app boot delay are not measured. Packaged startup tasks and scheduled tasks are not yet covered.
- **Review app activity by date.** In Usage, choose Day or 7 days and pick a date from the calendar. The date field and calendar follow the selected theme.
- **Inspect activity details.** Right-click a row in Services, Connections, or Usage and choose **Properties**.
- **Investigate a spike after it passes.** Open History to compare activity before, during and after a spike. Review matching Windows events, then save the incident to reopen or share. Frozen timelines show recorded clock times; selected-moment resource readings wrap and scroll when needed. Find captures again in **History → Saved incidents**. Enable **Keep history across restarts** to checkpoint recent observations for recovery after an unexpected exit.
- **Read the selected interval.** Click the chart to see the recorded CPU clock and temperature, memory in use, GPU clock and temperature, disk throughput, and network receive and send rates under **Reviewing**.
- **Catch the next slowdown.** Set automatic captures for sustained spikes in system, app or service activity. Use 24-hour and 7-day trends to spot recurring peaks in readings such as commit utilization and paging reads.
- **Capture memory pressure and network lag.** Trigger an incident on sustained commit utilization or paging reads, or on consecutive slow replies or timeouts for a configured network probe target.
- **Attribute slow disk activity.** Opt in to a short volume trace on automatic disk incidents to see the issuing processes and attribution coverage in History. The trace requires the desktop app running as administrator.
- **Investigate intermittent network lag.** Enable latency probes for your own targets and compare round-trip times and timeouts with traffic in History. The empty target field shows `8.8.8.8` as an example; enter a target to enable probing.
- **Keep evidence across sign-out.** WinMon attempts to finish pending automatic incidents with the samples collected so far when Windows signs out.

Choose **Small multiples** to compare resources on aligned timelines, each with its own scale. Choose **Focus: Network** to see receive and send separately for the selected adapter.

| Small multiples | Focus: Network |
| --- | --- |
| [![Aligned resource charts](docs/example/example_small_multiples.png)](docs/example/example_small_multiples.png) | [![Network receive and send history](docs/example/example_focus_network.png)](docs/example/example_focus_network.png) |

![WinMon History comparing process activity around a CPU spike](docs/example/example_history.png)

## Make it yours

WinMon dialogs use a thin, theme-colored divider beneath the title bar.

The signed desktop installer offers **Background collection: Collect resource history when WinMon is closed**, unchecked by default. Selecting it installs and enables the background collection service with administrator approval. Leaving it unchecked keeps any existing service and history unchanged. If setup fails, WinMon still installs; retry in **Settings → Background collection**.

Background collection changes in Settings take effect when you press **Save**. If setup fails, the dialog shows its error details and keeps your checkbox choice for retry. **Repair** can replace the old protected developer-test collector with the signed version while retaining recorded history and a backup of the old installation.

Background collection records primary-disk latency and paging reads for Ask AI while WinMon is closed. If an older installation lacks these readings, **Repair** with a current build enables collection for future readings.

Re-enabling the same signed collector starts the existing installation instead of reinstalling it. Settings shows **Saving…** while it verifies that collection has started.

After an in-app update, required network, hardware sensor and background collection service updates share one administrator approval. Declining it skips the group; compatible installed services continue to be used. Individual service installation and repair in Settings still request their own approval.

The signed desktop uninstaller offers to remove WinMon services, selected by default, with one administrator approval. Service removal affects all Windows users and other WinMon copies. Background history is kept unless you select **Delete recorded background history**. PawnIO, user preferences and desktop session history are kept. If cleanup fails or approval is declined, app uninstall still finishes and reports the affected components.

- **Background collection** is optional in the signed desktop installation. Enable it in Settings to record seven days of machine resource trends while WinMon is closed or you are signed out. View them under **History → Longer trends → This computer**. The service also keeps one hour of recent resource readings at two-second resolution. On startup, WinMon fills missing periods in recent charts up to your selected history retention, keeping desktop observations where they overlap. It makes one catch-up read shortly after live sampling starts to recover the service checkpoint's trailing readings. Background readings contain no process attribution, application usage or connection inventories, and unavailable readings remain gaps. Desktop builds can read an installed collector's history without a bundled setup helper; Microsoft Store builds cannot. Setup requires administrator approval. Disabling collection retains recorded history within its retention windows. Use **Clear background history** in Settings to delete both histories, including temporary snapshots left by interrupted writes. Removing the collector with history clearing also deletes retained history if its service registration is already missing. If the service rejects its recent-history file, it preserves that file and reports a save error; clearing background history allows recent recording to resume.

Keep live gauges in an always-on-top Compact view, or customize the full dashboard with themes and named chart palettes you can import and export. In Appearance → Theme & Charts, Preview CPU Focus shows CPU usage and temperature alone. Check hardware temperatures where supported, stress-test your CPU or GPU, and benchmark memory, disk and internet speeds from **Tools → Performance Tests…**. The sidebar uses short CPU/GPU, Memory, Disk and Network labels, with the full test title above each section. The window runs one test at a time and keeps the active test's status and Stop button visible as you switch pages. **F5** starts or stops the current test. While a test runs, the taskbar button shows progress and Windows stays awake. A test that ends while you are on another page is marked **Finished** in the sidebar until you open it. If a test is slow to stop after **Stop and close**, closing the window again closes it at once.

GPU stress tests automatically progress through shader, geometry, and texture workloads. Advanced GPU options select an individual workload, and results include separate throughput for each measured phase.

The optional hardware sensor service reports CPU readings first. If a motherboard or GPU sensor times out and the service can recover safely, CPU monitoring resumes while that category stays unavailable until the service restarts.

Expanded CPU and GPU gauges keep the last valid fan speed through two missed readings, for up to eight seconds from the last reading.

**Tools → Hardware Info** shows the motherboard manufacturer, model and board version in the dialog and its copyable report.

The Disk Speed Test compares repeated passes and lets you inspect individual results. The Network Speed Test keeps available M-Lab results when a connection drops and fits the Cloudflare chart to completed requests.

Use the optional [performance log](docs/APP.md#record-winmon-performance) to investigate slow WinMon updates.

[Explore layouts and themes](docs/example/README.md#appearance-examples) · [View platform requirements](docs/APP.md#platform-requirements)

## Ask AI in WinMon

Each chat message has a bold header with a neutral person icon for your messages or a robot icon for replies. The robot icon and Ask AI send button use the current accent color. Reply headers show the provider and model when available. Replies display Markdown headings, emphasis, lists, and code during the chat and when you reopen it from History. Copy retains the original message text.

Turn on **Show token usage** in **Preferences → Ask AI** to see the chat total above the prompt and a token count beneath each reply. Expand a reply’s count to see its input tokens, output tokens, and model requests.

Select **Suggestions** in the Ask AI footer to browse example questions by topic or open **All prompts**. Selecting a suggestion fills the question box in the current display language. **Inspect selection** fills the question box from the active tab in Processes, Services, Connections, Usage, or Startup Apps. With no selection, it fills in a tab overview. When Ask AI is enabled, **Ask AI** is also the first right-click action on rows in those tabs and fills a question for the clicked row. In Connections, it asks about traffic for an app row or ownership for a row with one identifiable local port. App-specific prompts use `explorer.exe` when there’s no selected executable. Prefilled questions highlight the first value you can edit and ask before replacing a draft. Select **Ask AI** when the question is ready. The data button beside **Suggestions** shows **Off**, **Review**, or **Auto** for cloud providers. Open the menu for the full policy and provider name.

Chat history groups saved conversations by the local date they were last updated. Scroll through the list to reach older chats, including chats within the same day. Click a row or press Enter to load its conversation and snapshots. Each row shows the question, provider and time, with a trash button for deleting that chat. Unreadable chats no longer prevent the others from opening; select Retry to refresh the list. A saved chat is limited to 8 MiB; if saving exceeds the limit, its previous saved version is retained.

Ask “Which services are using my computer the most?” to rank live Windows service hosts by CPU. You can ask for private memory or process I/O instead. Services that share a host appear together with one measurement.

Ask “What process is using port 47993?” to look up the current local port owner directly in WinMon. Follow up with “What can you tell me about that PID?” for live process details when the lookup identifies one owner.

Ask “What can you tell me about the Dropbox app running on this computer?” to see CPU, memory, and I/O readings and the parent process for matching live processes. Ask “Are there any orphaned dotnet processes?” to find processes whose parent is no longer running.

Ask “Who listens on TCP port 47993?” to limit a lookup to TCP listeners.

Ask “Is Codex signed?” to check the digital signature of a running app's processes, the same check as the **Signature** line in Properties. Only the result and publisher are sent, never the file path.

Ask “What capture rules do I have?” to list whether automatic captures are on, the wait between captures, and each enabled rule. The reports folder and network probe addresses are not sent.

OpenAI and Claude can also look up a port's owner or a single running app's live readings when you phrase the question your own way, in any language, such as “who's on 8009?” or “how much memory is Codex using right now?”.

Ask “What ports is Codex listening on?” to list a running app's listening TCP ports and bound UDP ports, with a count of its other TCP connections. A follow-up such as “How many connections does PID 34028 have open?” reads one process. The model chooses this read, so it needs a provider and model that call tools.

Ask “Did my PC shut down unexpectedly this week?” or “Any disk errors yesterday?” to count Windows System log events by category: unexpected shutdowns, hardware (WHEA) errors, disk and file system errors, display driver resets, firmware CPU speed limits, services that stopped unexpectedly, low virtual memory, and Windows update installs and failures. Ask AI sends counts and times only, never event messages. This read is also chosen by the model.

Ask “CPU temp over last week” or “GPU temp over last week” for the previous calendar week. Follow up with “last 7 days” for a rolling week or “what about yesterday?” for the previous local day. Ask AI shows the dates, recorded coverage, average and timestamped peaks.

Ask “disk latency over last week” for the primary disk or “secondary disk latency over last 24 hours” for the secondary disk. Ask AI shows the resolved window, recorded coverage and timestamped peaks. A time-only follow-up keeps the same disk. Ask AI can also compare disk activity on the primary and secondary disks, such as C: and D:, over a recent window, and plot either disk's activity. Questions about peaks or spikes list up to five separate spikes, each with its start, end and duration.

Ask “Which apps used the most CPU in the last 12 hours?” for a ranking by recorded CPU time. Ask AI shows the resolved range and how much of it was recorded.

Ask “Sample performance for 30 seconds” for a bounded live observation, “Is background collection working?” for recent archive coverage, or “Show top processes by handles” for a live count ranking. For a one-time threshold recording, ask “Record an incident if CPU exceeds 90% for 5 seconds within 60 seconds”. Approve the recording locally; no incident is saved unless the condition holds.

Ask “Do I need more disk space?” for current free and total space on local fixed drives. Ask “Show live memory pressure” for available RAM, commit and paging, or “How much VRAM am I using?” for dedicated and shared GPU memory.

Ask “Are any of my disks getting full?” to check current free space on local fixed drives.

Ask “Why is my PC slow?” to check recent resource pressure and leading processes, or choose **Explain spike** on a selected reading in History or an opened saved incident. Ask about a named app’s usage, crashes, or hangs, or check connection lag using recorded network probes.

Ask “How has my computer been performing over the last 24 hours?” to summarize desktop trend readings and fill gaps from background collection when available.

The dashboard can shrink to 600 DIPs. Below 900 DIPs of dashboard space, select the Search icon or press Ctrl+F to open a search row. The Processes toolbar hides its system-wide counts, and the meters keep their peak ticks while hiding the peak numbers. Arc meters stay in one row and use smaller type for the main readings in the narrowest tiles. Opening Ask AI adds a sidebar of at least 280 DIPs, for a combined minimum of 880 DIPs.

Enable **Ask AI** in Preferences, then open the resizable panel beside the chart in the full WinMon window. The panel remembers its width across restarts. The gauges keep the style chosen in Preferences as the panel is resized. Choose OpenAI or Claude under **Cloud**, or Ollama, LM Studio, Jan, Unsloth Desktop, or llama.cpp under **Local**. The Cloud heading notes that API usage may incur charges. When no Ollama URL is saved, WinMon uses the local address from `OLLAMA_HOST` or defaults to port 11434. Preferences shows a setup link and hint for each local provider and a key page link for each cloud provider. Click **Load models** above the **Chat model** picker for either cloud or local setup, or use **Enter model ID manually**. WinMon remembers the model for each provider and the address for each local runner. You can remove a saved API key. Choose a mode in the **WinMon data** menu to ask about live performance, disk latency and CPU temperature, app usage, hardware, per-app network traffic, recorded activity around a specific time, or recorded app crashes for a local date or the last 24 hours. Ask AI checks saved background readings when desktop history misses that time. Reopen or delete individual chats and their snapshots from **History** in the Ask AI panel. WinMon keeps the 100 most recently updated chats. Follow-up replies link to earlier snapshots under **WinMon data used**, with the source and observation time. Ask AI can combine several skills in one turn. Cloud providers default to **Review every time**, which previews fresh snapshots. **Auto-approve** sends snapshots, including detailed readings, without a preview. WinMon remembers your choice for each provider across chats and restarts. You can also draft and edit capture rules for system or named-app CPU, CPU or GPU temperature, memory commit, paging reads, or primary disk latency. [Set up Ask AI](docs/APP.md#ask-ai)

With WinMon data enabled, Ask AI can read up to seven days of retained resource history and plot CPU utilization, GPU utilization, paging reads, memory commit, CPU and GPU temperatures, and disk latency. It can also rank apps by usage or recorded crash count. Charts appear inside the reply and reopen with saved chats. Select **View data** to see the plotted values.

Use **Suggestions** to investigate a slowdown at a specific time or a choppy video call, check GPU temperature, or see what triggered the last capture. You can also chart RAM, temperatures, disk latency, and weekly paging, commit, and GPU history. Labels for questions that cover a set period show it. When **WinMon data** is off, the menu says so, because answers then can’t use this PC’s readings. The capture suggestions include GPU temperature, memory pressure, paging reads, and CPU for a named app.

Ask AI can find saved captures by resource and date and compare two specific incidents by ID. Choose a metric both recordings contain to compare incidents with different triggers. [Search and compare recordings](docs/APP.md#use-the-ask-ai-panel)

Ask “Record the next 60 seconds” and select **Start recording** to save the live readings as a local incident. Select **Analyze incident** in the confirmation, or reopen the recording from **History → Saved incidents**. [Record an incident](docs/APP.md#use-the-ask-ai-panel)

With OpenAI or Claude, ask about this PC in any language. The model chooses the readings and the period, and receives this PC’s local date and time with the question while WinMon data is on.

For open questions, Ask AI can read in up to three steps, such as finding a CPU spike in History and then checking which process caused it. **Review every time** asks before each step sends new readings to a cloud provider. [Combine readings](docs/APP.md#use-the-ask-ai-panel)

If the model asks WinMon for a reading in a form it can't use, WinMon tells the model what was wrong so it can ask again, instead of ending the answer. If a reply is cut off, has readings without analysis, or fails, select **Retry**. It reuses the readings already collected, even after you switch models. [Retry a reply](docs/APP.md#use-the-ask-ai-panel)

Replies based on WinMon data include buttons that open the recorded time in History, show the app in Processes or draft a capture rule. A request such as “Show me vmmem in Processes” or “Take me to the largest CPU spike in History” follows the matching button by itself. Questions in other languages do this when they use the button's own wording. [Follow up on a reply](docs/APP.md#use-the-ask-ai-panel)

Ask AI slowdown diagnosis checks resource pressure, network probes, and per-app traffic over the same period and shows coverage for each source. [Investigate a slowdown](docs/APP.md#use-the-ask-ai-panel)

## Use WinMon from a terminal or coding agent

- **WinMon CLI** gives you an interactive terminal dashboard with the local time after its LIVE indicator, scriptable JSON reports, unattended incident capture and export from saved history archives. [CLI guide](docs/CLI.md)
- **WinMon MCP** answers questions like “Why is my PC slow?” in Codex and Claude Code. It can summarize saved trends, inspect detailed desktop history and disk traces, compare saved incidents, and record or watch for bounded incidents on request. Historical diagnosis combines local performance readings and saved incidents, and checks Windows event logs when saved event coverage is incomplete. The standalone installer can register with Codex Desktop even without a Codex CLI alias on PATH. [MCP setup and diagnostic examples](docs/MCP.md)

![WinMon CLI watch showing five live resource panels and a ranked Processes table](docs/example/example_cli_processes.png)

Both tools have their own installer and portable ZIP. [Download packages](https://github.com/galenblakeman/WinMon/releases/latest) · [Migrate from older bundled releases](docs/INSTALLER-MIGRATION.md)

[Build from source](docs/DEVELOPMENT.md#build-and-test) · [Privacy](docs/PRIVACY.md) · [Report an issue](https://github.com/galenblakeman/WinMon/issues) · [MIT License](LICENSE)

Help → About WinMon links to a list of third-party licenses for the desktop app and optional sensor service.
