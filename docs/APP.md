# WinMon App guide

[All guides](USER-GUIDE.md) · [WinMon CLI](CLI.md) · [WinMon MCP](MCP.md) · [WinMon examples](example/README.md)

[Install and tour](#get-started) · [Charts](#your-system-at-a-glance) · [Activity](#see-the-app-behind-the-processes) · [History](#catch-the-spikeeven-after-it-passes) · [Ask AI](#ask-ai) · [Settings](#make-it-yours)

## Platform requirements

WinMon is distributed for Windows x64 and bundles .NET 10. The desktop installer's configured minimum is Windows 10 version 1607 (build 14393); the Store package manifest requires version 1809 (build 17763). These are packaging limits, not proof that every intervening Windows version has been tested. Use a Windows edition/version supported by [.NET 10's OS policy](https://github.com/dotnet/core/blob/main/release-notes/10.0/supported-os.md).

See the [capture details](example/README.md#about-these-examples) for the WinMon version, Windows build and package configuration used in the examples. Older Windows releases, ARM emulation and installed Store behavior were outside the screenshot checks. Translucent system backdrops require Windows 11 build 22621 or later. Other systems use opaque theme colors.

## Get started

In WinMon, open **Help → Guided tour → Start with the basics**. The four callouts use your current dashboard and recorded readings to explain the CPU gauge, the chart range, process ranking, and finding a recent peak. The same submenu opens individual tours for **Gauges**, **Charts**, **History**, **Automatic captures**, and **Activity tables**.

Choose **Read aloud** to hear the current step using the Windows voice. Changes you try to gauges, charts, history range, rankings, or filters are temporary. Choose **Keep changes** when finishing or exiting the tour to retain those preferences. The tour restores your previous navigation and live or paused selection. The Automatic captures tour takes you through reviewing a practice rule. To configure an operating rule, use **Preferences → Automatic captures**.

The **Charts** tour walks through **Overlay** for lining up activity across resources, **Heatmap** for spotting busy periods, and **Focus: CPU** for a larger view of CPU activity. Use the highlighted **Chart** dropdown to try each mode, then change the chart range and try pausing and returning to Live.

Playback starts when you open a tour. In Charts, playback switches layouts using your own readings. Select **Pause tour** at the left of the callout or interact with the guided view to take over. **Resume tour** continues from the current step. With **Read aloud** on, playback waits for the step narration. Playback leaves **Finish** to you and stops before the automatic-capture rule exercise or the chart’s hands-on **Pause and return to Live** step.

[Download the latest release](https://github.com/galenblakeman/WinMon/releases/latest), then choose how to run WinMon:

| Option | How it works |
| --- | --- |
| **Installer** | Install for your Windows account, with a Start menu entry and an uninstaller. |
| **Portable ZIP** | Extract into a writable folder and run `WinMon.exe`. The included `portable.flag` keeps preferences beside the app. |

WinMon targets **Windows x64** and bundles its .NET runtime, so no separate .NET installation is required. Ordinary monitoring runs without administrator rights or a network service.

For a standalone executable, create an empty `portable.flag` beside `WinMon.exe` before launching to enable portable settings. Otherwise, preferences are saved in `%LOCALAPPDATA%\WinMon\settings.json`. If that file cannot be read, WinMon starts with default settings and keeps the unreadable file as `settings.invalid.json` beside it. If that backup fails, saving defaults is blocked until the original can be preserved.

Developers can also create an [MSIX / Microsoft Store build](../packaging/msix/README.md) using the packaging tools. Store builds use Store-managed updates instead of the GitHub updater.

## Your system, at a glance

Keep the whole picture in view while you work, play or troubleshoot. WinMon puts live resource readings above a shared timeline, so you can see how CPU spikes, disk activity and network transfers line up.

- **Watch the resources that matter.** Monitor CPU, physical memory, GPU, network throughput and up to two disk volumes. Hide individual chart traces to focus the view while recording continues.
- **Choose monitored devices.** Preferences → Monitored devices contains primary and optional secondary disk volumes, the network adapter, and the graphics processor. GPU defaults to Automatic, which follows the busiest engine across all GPUs. Choose a GPU by model name to keep its resource readings fixed to that device. A missing chosen GPU shows unavailable readings and stays selected until you choose another device or Automatic. Process GPU readings still cover all GPUs. Hardware sensors and Process traffic each have their own Preferences page and status indicator. History holds retention settings. Appearance holds the gauge peak marker and temperature units. All pages share Save and Cancel.
- **Compare now with a recent spike.** In Full and Compact views, a gauge with each resource reading shows its current level; the dark line marks its highest reading over the peak window. Preferences → Appearance → Gauges → Gauge peak marker offers **1, 2, 5 or 10 minutes**, defaulting to **2 minutes**, independently of the chart range. Arc and history gauges show a small peak-marker icon and value beside the CPU, memory, disk and GPU names. These small labels always use native values: used RAM, disk throughput or GPU memory where available, taken at the moment utilization peaked; otherwise the percentage remains. The large current readings stay the same. Hover a gauge or peak label, or focus a resource with the keyboard, for the peak value, local time and age in the resource tooltip. Network shows its download peak with the same icon, using a compact rate such as **8MB/s**. Its tooltip gives the full rate and automatic gauge scale; both use the peak window. An unavailable reading leaves its gauge and corner label empty.
- **Choose chart resources.** Open the gear beside the chart selector to show or hide plot series. Escape closes the popover. Each chart view, including each Focus resource, remembers its own series selections and time range between launches. Focus starts with only the selected resource, which stays checked. Disk Focus also shows throughput and response time for the focused disk. Gauges stay live regardless of which chart series you show. To restore the defaults, use Preferences → Appearance → Theme & Charts → Reset chart view settings and save.
- **Read the effective CPU clock.** The clock under the CPU gauge, in its details and in the CLI is the effective clock, as Task Manager reports it: Windows' base speed scaled by the processor performance Windows reports. It rises above the rated clock while boosting and falls at idle. It shows a dash for the first second after sampling starts or resumes. Hardware Info’s maximum clock remains the reported specification.
- **See why a tile changed.** Hover a resource tile, or focus its gauge, chart checkbox or compact box, for live CPU, memory, disk, network or GPU details.
- **Check memory pressure.** Memory details include **Paging reads / sec** (disk read operations used to resolve hard page faults, not faulting references or pages), **Standby** (reusable cached pages), **Modified** (pages requiring a write before reuse), **Free and zero**, and **Compression store** (the compression process working set, not the uncompressed size). Compression is unavailable when Windows does not expose that process. The existing cache value is labelled **System cache** and remains distinct from standby. The first paging-rate sample and missing counters show unavailable, not zero. Copy capture, automatic reports and resource CSV exports include the same meanings.
- **Find the busiest processes.** Rank by CPU, GPU, memory, GPU memory, I/O, thread count or handle count, with application icons and history sparklines that follow your selected metric.
- **Look beyond the latest number.** Switch between 2, 10, 30 and 60-minute chart ranges, subject to your retained history, and inspect earlier samples.
- **Choose how history looks.** Hover over **Chart** or its dropdown for descriptions of the chart types. The dropdown offers overlaid traces, aligned small charts, a heatmap timeline, one chart per logical processor, the busiest apps stacked over time and Focus choices for each configured resource. With hardware sensors enabled, it also offers a Temperature chart. Small multiples, Heatmap and Focus fit their labels beside the plot; Small multiples and Heatmap label each lane with its range, such as 0–100%. On long ranges, each point across Overlay, Small multiples, Heatmap and Focus shows the highest reading it covers, so quiet periods read a little high. Resource traces add a faint band down to the lowest reading. Focus: Network draws receive as a solid line and send as a dashed line on one scale. Focus: CPU shades the kernel share under the total. Focus: Memory fills the area under RAM in use and draws committed memory as a dashed line against the commit limit. Its legend sits inside the plot, with the other visible resource lanes below. Focus: Disk adds an I/O lane (read solid, write dashed) and a response-time lane, each labeled with its range. Focus: GPU adds a dotted dedicated-memory line. Readings Windows does not supply leave gaps. Overlay shades the area under its traces only when two or fewer resources are shown, so crossing lines stay readable. Disk choices include their drive letters. Choosing a hidden Focus resource shows it again. WinMon remembers the selection. Chart clicks, Capture mode and automatic capture markers work in every view.

- **See what caused a spike.** Choose **Top processes** in the chart dropdown to stack the five busiest apps over the chart range, with everything else in one **Other processes** band. It ranks apps by the Processes sort: CPU, memory (private bytes), I/O, GPU or GPU memory; thread and handle sorts use CPU. Processes from the same executable are added together. An app keeps its color while it stays in the top five. The scale fits the bands currently drawn. Hover for each app's value at that moment, or click to inspect the interval as in the other charts. Memory's **Other processes** band counts only the apps WinMon keeps between samples, so it can read low.
- **Inspect each logical processor.** Choose **Logical processors** in the chart dropdown for a CPU history graph per logical processor, each on its own 0–100% scale. The grid starts directly with the processor cells, without a processor-count or scale header. The CPU gauge and process percentages still measure the whole machine. Click any graph to inspect an interval; arrow keys and Capture work as usual. Selecting this view restores CPU if hidden. Short cells use compact sparklines, with exact values in their tooltips. On long ranges, each point on a graph shows the highest reading it covers, so short spikes stay visible.
- **Compare temperatures.** In the desktop app, the live **Focus: CPU** chart offers an **Enable sensors** button when monitoring is off. It opens **Preferences → Hardware sensors**. Turn on hardware sensors there and choose **Save** to make the **Temperature** chart available. It plots the CPU, GPU and configured drive temperatures that WinMon can read. Choose Celsius or Fahrenheit under **Preferences → Appearance → Theme & Charts → Temperature units**. A missing reading or a change of sensor breaks the trace. CPU, Disk and GPU **Focus** charts show available temperature readings alongside activity, with a thin temperature trace and a scale on the right. In **History → Longer trends**, select a temperature series to see its recorded minute peaks. To save evidence of a sustained spike, set a [temperature capture rule](#automatic-captures).

| Small multiples | Focus: Network |
| --- | --- |
| [![WinMon showing aligned resource charts with their labels beside the plots](example/example_small_multiples.png)](example/example_small_multiples.png) | [![WinMon showing a focused network chart with a throughput scale](example/example_focus_network.png)](example/example_focus_network.png) |
- **Give either section more room.** Collapse the chart with the chevron at the right of its header, or collapse the activity panel with the chevron beside its tabs. Headers stay visible; use the same chevron to restore a section, change the chart type or period or click Live/Capture to open the chart, or click an activity tab to restore that panel. WinMon remembers both collapsed states and the previous chart/panel split across launches. Monitoring and Usage recording continue while collapsed.
- **Keep it close.** Select **Top** in the title bar to keep WinMon above other windows, minimize it to the notification area, or bring it forward with a configurable shortcut. Its highlighted background shows when it is enabled.
- **Use less screen space.** Choose **View → Compact view** for the same live resource gauges, colors, details and configured peak marks shown in Full view. Resource names are plain labels in both views; chart-series checkboxes live inside the chart. The selected gauge style, including **None**, applies to both views. **Full** restores the dashboard and its size. Preferences → General → **Startup view** can reopen the last used view (the default), or always start in Full or Compact view. You can still switch views during a session. The File menu is available in Full view.

- **Fit a narrow window.** The dashboard can shrink to 600 DIPs. Below 900 DIPs of dashboard space, select the Search icon or press **Ctrl+F** to open a search row. The Processes toolbar hides its system-wide counts, meters keep their peak ticks but hide the peak numbers, and arc meters stay in one row with smaller type in the narrowest tiles. Opening Ask AI adds a sidebar of at least 280 DIPs, for a combined minimum of 880 DIPs.

![WinMon Compact view with live CPU, memory, two disks, network and GPU gauges](example/example_compact.png)

## Ask AI

1. Open **Preferences → Ask AI** and select **Enable Ask AI**.
2. Under **Cloud**, select **OpenAI** or **Claude** and use the link below **API key** to open that provider’s key page. Sign in, create a key, and paste it into WinMon. The selected provider receives your chat messages. The dropdown notes that API usage may incur charges. [OpenAI Platform API keys](https://platform.openai.com/api-keys) · [Claude Console API keys](https://platform.claude.com/keys/api-keys)
3. Under **Local**, choose [Ollama](#set-up-ollama), [LM Studio](#set-up-lm-studio), [Jan](#set-up-jan), [Unsloth Desktop](#set-up-unsloth-desktop), or [llama.cpp](#set-up-llamacpp). Use **Download and set up** for the selected runner. Choose a model loaded on your PC for local inference.
4. Click **Load models** above **Chat model**, then choose a model and save. A single local result is selected when you have no current model. Available cloud recommendations are marked in the list for you to choose. Use **Refresh models** to check again or **Enter model ID manually** to type a model ID. Loading models sends no chat message.
5. After saving, **Ask AI** appears beside **History** in the full window. Use **Enter** to send and **Shift+Enter** for a new line. **Stop** cancels an active reply. **New chat** starts a blank conversation and keeps your saved chats. Change providers in **Preferences → Ask AI**.

WinMon remembers the model for each provider and the API address for each local runner. If the current model is missing from a refreshed list, WinMon keeps your choice and shows a message. Keys are saved separately in Windows Credential Manager. A saved local key applies to the address it was saved for. **Remove saved API key** takes effect when you save Preferences.

### Set up Ollama

1. [Download Ollama for Windows](https://ollama.com/download/windows), install it, and leave Ollama running in the background. [Ollama on Windows](https://docs.ollama.com/windows)
2. Open PowerShell and run `ollama run gemma3:1b` to download and try a local chat model. You can substitute another local model that fits your hardware. To disable Ollama's cloud features, follow the [local-only setup instructions](https://docs.ollama.com/faq#how-do-i-disable-ollamas-cloud-features) and restart Ollama. [Ollama model library](https://ollama.com/library)
3. In **Preferences → Ask AI**, enable Ask AI and select **Ollama**. Keep the prefilled **Local API address** if it matches your server. WinMon uses a saved address when present, otherwise a supported local `OLLAMA_HOST` value or `http://127.0.0.1:11434/v1/`.
4. Click **Load models**, select the downloaded model, and click **Save**.

### Set up LM Studio

1. [Download LM Studio for Windows](https://lmstudio.ai/download?os=windows), install it, and open the app.
2. In **Discover**, find and download a chat model that fits your hardware. [Download a model in LM Studio](https://lmstudio.ai/docs/app/basics/download-model)
3. In the **Developer** tab, start the local server and keep it on localhost. Leave it running while you use Ask AI. [Run the LM Studio server](https://lmstudio.ai/docs/developer/core/server) · [LM Studio offline operation](https://lmstudio.ai/docs/app/offline)
4. In **Preferences → Ask AI**, enable Ask AI and select **LM Studio**. Use `http://127.0.0.1:1234/v1/` as the **Local API address**. If you changed the server port, update the port in WinMon and keep the `/v1/` path.
5. Click **Load models**, select the downloaded model, and click **Save**.

### Set up Jan

1. In Jan, load a local model. Open **Settings → Local API Server** and start the server. Keep **Execute Tools on Server** off so WinMon can handle its own data requests. [Jan Local API Server](https://docs.jan.ai/desktop/api-server)
2. Select **Jan** in WinMon and use `http://127.0.0.1:1337/v1/` or update the port to match Jan. Keep Jan’s API prefix set to `/v1`. Enter an API key if you configured one there. Click **Load models**, select the local model, and save.

### Set up Unsloth Desktop

1. Load a local model in Unsloth Desktop. In **Settings → API**, note the local base URL and create an API key. [Unsloth API setup](https://unsloth.ai/docs/basics/api)
2. Select **Unsloth Desktop** in WinMon. Keep the prefilled `http://127.0.0.1:8888/v1/` if it matches the address in Unsloth, or update it, then paste the key. WinMon accepts the loopback base URL with or without `/v1`. Click **Load models**, select the local model, and save.

### Set up llama.cpp

1. Start `llama-server` with a local model, or load a model in Llama Windows. For Ask AI data tools, use a model and chat template that support tool calling. [llama.cpp server](https://github.com/ggml-org/llama.cpp/blob/master/tools/server/README.md) · [Llama Windows](https://huggingface.co/blog/huggingface/llama-windows)
2. Select **llama.cpp** in WinMon. Use the server’s loopback address with `/v1/`, for example `http://127.0.0.1:9931/v1/`. Enter an API key if the server requires one. Click **Load models**, select the model, and save.

### Use the Ask AI panel

Select **Show token usage** next to **Enable Ask AI** in **Preferences → Ask AI**. It starts off for new setups. The token count beneath a reply expands to show input and output tokens and the number of model requests. Input can include earlier messages and WinMon readings. It also counts WinMon's instructions each time a model receives them, including when Claude reads them from its cache at a lower price. If the model requests readings and then receives them in a second call, both requests count toward the reply. The chat total above the prompt includes reported usage from saved replies. **Reported chat total** means some replies lack a full count.

Each reply shows its provider and model name. Hover over the header to see the full label when it is truncated. Hover over a question or reply, or use **Tab** to focus its copy button, to copy that message’s text.

With WinMon data enabled, try **“Plot paging, memory commit, and GPU utilization over the last seven days.”** Paging is measured in reads per second, commit as a percentage of the sampled commit limit, and GPU utilization as a percentage of the busiest engine. History charts show observed peaks per displayed interval and break where readings are missing. Temperature charts use Celsius, disk latency uses milliseconds, and charts for those metrics and GPU utilization break when the selected sensor, drive, or adapter changes. App charts rank the recorded values horizontally. Expand **View data** for the plotted values. Charts stay with the reply in **History**.

Use the data button on the left of the Ask AI footer to choose how the selected provider can use readings. The button shows **Off**, **Review**, or **Auto** for cloud providers and **Off** or **On** for local providers. The menu shows the provider and full mode names. WinMon applies the choice immediately and saves it for that provider across chats and restarts. Cloud providers start at **Review every time**. Local providers start at **Off**, and a legacy data-access opt-in enables **On-device**. Saved modes take precedence.

Use **Suggestions** in the center of the footer to browse questions by topic or see **All prompts**. Selecting an example fills the question box in WinMon’s display language and asks for confirmation if it would replace a draft. Edit the question as needed, then select **Ask AI** to send. If **WinMon data** is off, a note at the top of the menu asks you to turn it on for answers based on this PC’s readings.

The primary **Inspect selection** suggestion uses the selected row in the active tab. It asks about the running app in **Processes**, the service or service host in **Services**, and CPU time in **Usage**. For a live Usage view it uses the session, and for a single archived day it uses that date. Other Usage views use the last 24 hours. In **Connections**, app rows ask about traffic and rows with a single identifiable local port ask about ownership. In **Startup Apps**, the question targets the selected registration, including disabled entries. Without a selection, the question summarizes the tab. WinMon highlights the first inserted value for editing.

To start from a specific row, right-click it and choose **Ask AI**. WinMon fills the question from the clicked row so you can review and edit it before sending. To start from a time on the chart, select **Explain spike** in Detailed history. [Follow the recorded-spike example](example/README.md#explain-a-recorded-spike-with-ask-ai).

- **Off** keeps WinMon readings out of the conversation.
- **Review every time** shows a preview before the cloud provider receives fresh readings.
- **Auto-approve** sends the first fresh reading without a preview. If a cloud model asks for another reading after seeing WinMon data, WinMon shows that later reading for approval before sending it.
- **On-device** enables readings for a local model.

With readings enabled, Ask AI can use these skills from any tab.

- **Live performance** reads CPU, memory, primary disk, network, and GPU from the latest desktop sample, even when the chart is paused. Ask **“Tell me about my process usage”** for a live CPU ranking, or name a metric such as memory. WinMon collects the snapshot for these questions before contacting the model.
- **App usage** ranks up to five apps by recorded CPU time, I/O, or GPU time, including apps that have exited. Ask **“What apps have been using my computer the most?”** for desktop session totals. Specify **today**, **yesterday**, **this week**, **the last seven days**, or **the last 30 days** for calendar-day totals. Ask **“Which apps used the most CPU in the last 12 hours?”** or **“Give me top 5 apps over last day”** for the rolling 12 or 24 hours through the latest completed minute. A follow-up such as **“check last 12 hour usage”** keeps the previous ranking metric. WinMon keeps minute totals across restarts and reports the resolved range and recorded coverage.
- **Hardware Info** summarizes the installed CPU, motherboard, memory, graphics, drives, and network adapters using WinMon’s hardware inventory. Ask **“What can you tell me about my computer hardware?”** The snapshot omits serial numbers, drive labels, and network adapter aliases.
- **Network Traffic** uses Connections data to rank up to five apps each by download and upload. Ask **“Which apps are sending or receiving the most?”** or **“Which apps are using the network right now?”** for recent rates, or ask for byte totals over the last 1–30 minutes or since monitoring started. When you ask for totals without a period, WinMon uses the period selected in **Connections**. The snapshot reports how much traffic data was available. Per-process network monitoring must be enabled and producing data. The snapshot includes app names and traffic measurements and omits endpoints, addresses, and executable paths.
- **History** summarizes recorded activity around a time in your Windows time zone. Ask **“What happened around 2:15 p.m. local time today?”** WinMon checks two minutes on either side and reports observed coverage, resource averages and peaks, and CPU processes at the CPU peak when those details were retained. It checks desktop samples and local minute trends first. If neither covers the requested time, it checks saved **Background collection** readings, which contain resource measurements and aggregates. Include a local clock time and **today**, **yesterday**, or an ISO date such as **2026-12-17**. Ask AI prompts you for a date and time when it cannot resolve the period.
- **Process history** answers **“What was PID 14556 doing in the last 30 minutes?”** or **“Show process history for chrome.exe from 14:00 to 14:30 today.”** It summarizes CPU, GPU, working set, and I/O from detailed samples and keeps each process lifetime separate. It reports uncovered time and how often the target appeared in the retained samples.
- **Resource peaks** answers **“What drove my CPU peaks in the last hour?”** or **“Show GPU peaks over the last seven days.”** Choose a rolling window up to seven days for CPU, memory, GPU, and primary disk activity, or ask for paging, memory commit, temperatures, disk latency, disk read and write throughput, or network receive and send rates over the same range. Throughput history reports each direction in bytes per second, without a chart; network history has no per-app attribution. WinMon reports observed and missing time for the selected metric. Process details depend on whether the detailed sample at a peak is still retained. **Last day** means the previous 24 elapsed hours and **last week** means the previous local calendar week.
- **Compare peaks in one question** by asking **“What were the peak CPU usage and disk latency in the last 12 hours?”** Both measurements use the same rolling window. You can also give each measurement its own window.
- **CPU and GPU temperature history** answers **“CPU temp over last week”** or **“GPU temp over last week”** for the previous calendar week. **Last 7 days** means the rolling 168 hours. Calendar weeks use the local first day of the week. **Last day** and **last 24 hours** both mean the rolling 24 hours. **Today** starts at local midnight and **yesterday** runs between the two local midnights. Follow up with **“What about yesterday?”** or **“Last 7 days”** to change the window for the same temperature metric. Ask AI shows the resolved range, recorded and missing time, time-weighted averages, peak temperatures and the largest gaps. CPU temperature history depends on recorded readings from the optional hardware sensor service. Older parts of a calendar week may fall outside retained history.
- **Disk latency history** accepts the same rolling and local calendar windows. Ask **“Disk latency over last week”** for the primary disk or **“Secondary disk latency yesterday”** for the configured secondary disk. Ask AI shows the resolved dates, recorded and missing time, and the highest recorded latency readings. A follow-up such as **“What about today?”** keeps the same disk.
- **App Crashes** reads the Windows Application event log for **today**, **yesterday**, a specific ISO date, or the **last 24 hours**. With no period specified, it checks the last 24 hours. Ask **“Plot app crash history yesterday”** for a bar chart of up to ten apps ranked by recorded crashes. The snapshot includes the latest crash times, and the chart and snapshot both show log coverage. App hangs are excluded from crash counts.
- **System Health** answers **“Is the disk slow or the CPU hot?”** It uses current response times for the monitored disks and a fresh CPU temperature reading when hardware sensors provide one. WinMon’s default capture thresholds give the measurements context, while interpretation depends on the hardware and workload. The snapshot also shows disk active time, queue length, and a Windows CPU performance limit when available. For past readings, ask **“Show CPU temperature yesterday at 14:30.”** Ask AI uses recorded History and asks for a local date and time when it cannot resolve the request.
- Ask **“How hot is my GPU?”**, **“Show my GPU fan speed and clock speed”**, or **“What are my GPU’s warning and maximum temperatures?”** System Health uses readings for the GPU shown on the dashboard. Fan speed, graphics clock, and temperature limits depend on what the adapter and driver report.
- **Disk Capacity** answers **“Do I need more disk space?”** locally from the free and total bytes on each fixed drive. It marks drives at 90% used or more. Models can also request this reading as part of a broader question.
- **Memory Pressure** answers **“Show live memory pressure”** with available RAM, committed memory and its limit, and paging reads per second.
- **GPU Memory** answers **“How much VRAM am I using?”** with the sampled adapter, its busiest engine, dedicated memory used and total, and shared memory used. Ask **“What is using my VRAM?”** to see the five apps using the most GPU memory as well.
- **Slowdown diagnosis** answers **“Why is my PC slow?”** from the last 30 seconds. Try **“Why did my video call stutter in the last 10 minutes?”** or give a local date and time for a past slowdown. Ask AI checks CPU, committed memory, paging, disk response time, GPU usage, recorded network probes, and per-app traffic in the same window. The snapshot shows resource sample coverage, recorded probe attempts, and the time covered by app counter differences. Probe and app traffic evidence depend on the readings WinMon collected. **Explain spike** uses the window around the selected reading in Detailed history or an opened saved incident. If **WinMon data** is set to **Off**, Ask AI opens and prompts you to enable readings before retrying.
- **Network reliability** answers **“Was my connection dropping in the last 15 minutes?”** using recorded ICMP probes. Ask for the last 1–60 minutes or give a local interval, such as **“Was my connection dropping yesterday from 14:00 to 14:30?”** The preview shows recorded coverage, replies, timeouts, unavailable probes, and reply latency. Target addresses are represented by numbered labels in the snapshot. Enable **Record network latency** to collect this evidence.

To look up an app outside the usage ranking, ask **“How much CPU did Chrome use today?”** Use its displayed name or executable name. Ask AI shows the recorded coverage and asks for clarification when the requested period is unsupported. For application failures, ask **“Why does chrome.exe keep crashing?”** to see matching crash and hang signatures, including recorded modules, exception codes, and versions when available.

Ask **“How much CPU did csc use on 2026-12-17?”** to use one day of retained app usage. Slash-formatted dates such as **12/17/2026** also work. WinMon uses the local date order to interpret ambiguous slash dates and shows how much of the requested day was recorded.

Ask **“Show CPU and GPU peaks over the last hour”** to see both recorded metrics. For a local interval, ask **“Compare disk latency and paging from 14:00 to 14:30 yesterday.”** Ask AI shows each metric’s recorded coverage. Intervals can use today, yesterday, or one ISO date and two local clock times on the same day.

When you open a saved incident in Detailed history, **Explain spike** includes the before, during, and after comparison, nearby saved event metadata with log coverage, and any recorded volume I/O trace that overlaps that part of the incident. The preview includes the trace window and attribution coverage when available.

From Ask AI, try **“What triggered the latest capture?”**, **“Find saved CPU incidents yesterday”**, or **“Compare the last two disk latency incidents.”** Search uses the configured automatic capture folder and shows up to five matches per page, newest by recorded selection time. Filter by resource, **today**, **yesterday**, or an ISO date. Append **“page 2”** to reach older matches.

Select **Analyze incident** on a recording confirmation, including in a reopened chat. You can also ask **“Analyze incident #A1B2C3D4”** using an ID from saved-incident search. Ask AI uses the readings around the saved selection and any Windows events or disk trace evidence stored in the file. Resource searches include matching app and service triggers. Use **“Find saved memory commit incidents”** or **“Find saved paging reads incidents”** to narrow a memory search to one trigger.

To compare specific recordings, use their IDs from the search results under **WinMon data used**, for example **“Compare incident #A1B2C3D4 and #E5F67890 using memory commit.”** If the requested metric lacks readings in either recording, or if you omit the metric and the incidents have different triggers or saved metrics, Ask AI lists the measurements available in both. Reply with a choice such as **“Use GPU utilization”** to keep the same two recordings. Results show each recording’s average, peak, sample coverage, and before, during, and after readings for the chosen metric. File paths and trigger targets stay on this device.

Ask **“How much did OneDrive upload in the last 15 minutes?”** to look up a named app outside the network ranking. Ask **“How busy is the wuauserv service?”** for its current state and measured host usage. Shared host measurements cover the whole host.

Ask **“What starts at sign-in?”** for enabled and unknown-state startup registrations and the CPU time and process I/O WinMon observed for matching apps. The answer shows the period sampled after WinMon opened. Launch commands and registration paths stay local.

You can combine skills in a question, such as **“Which apps have been crashing, and is the disk slow or the CPU hot?”** WinMon collects the requested readings and shows one cloud approval preview for the combined results.

WinMon collects the readings itself for exact requests such as **“Which apps used the most CPU today?”** or **“Plot CPU usage over the last hour”**. For other questions, OpenAI and Claude models choose which readings to request, and they can work out a period in any language, such as **“Welche Programme sind gestern abgestürzt?”** To do that, they receive this PC’s local date and time with the question while **WinMon data** is on. Local models get the readings that WinMon recognizes in an English question, because small models may not request any.

For open questions, the model can take up to three rounds of readings before it answers. For example, it can find a CPU spike in History and then check which process caused it. In **Review every time**, each round of new readings needs your approval, and **Stop** works throughout. If a later step fails, the reply keeps the readings already collected under **WinMon data used**.

Ask **“Is my computer performing okay?”** or **“Do you see any performance issues?”** for a live performance and system health overview. In the same chat, **“recent 24”** switches to the last 24 hours of retained resource trends, app usage and application crash records. WinMon reports the recorded coverage for each source.

If a model cannot produce a usable answer, open **WinMon data used** to see any readings collected for the question. If there are no readings to show, the question stays in the prompt so you can edit it or switch models in Preferences.

Select **Retry** under the latest reply when it was cut off or has readings without analysis, or next to the status message when a question failed. You can switch the model or provider first. A retry uses the readings already collected for the question, and **WinMon data used** shows when they were collected. A different cloud provider receives them only after you review and approve them, including in **Auto**. The earlier reply stays until a better one is ready, and anything you have typed since is kept. To use fresh readings, ask the question again.

A reply based on WinMon data can have up to two buttons:

- **Show … in History** opens the time of the peak or crash, or its minute in **Longer trends** once the detailed reading has expired.
- **Show … in Processes** finds the app that led the readings. If it has closed, Processes opens at the recorded time.
- **Draft a … capture rule** puts an editable rule in the prompt. Nothing is saved until you send it and enable the draft.

WinMon chooses the buttons from its own readings, not from the AI model's answer. They never change a setting or stop a process. A button disappears when its time or app is no longer available.

Ask **“Are there any services I should disable?”** to review current service-host activity. Shared services appear under one combined host measurement. A usage reading alone cannot establish whether a service is safe to disable.

With WinMon readings enabled, ask **“What process is using port 47993?”** to check the current local TCP and UDP endpoints. WinMon answers locally with the process name when available, PID, protocol, and observed TCP state. Add **TCP** or **UDP** before **port** to narrow the lookup. This uses the Connections table independently of per-process traffic monitoring.

Ask **“Who listens on TCP port 47993?”** to look up TCP listeners only.

With WinMon readings enabled, ask **“What can you tell me about the Dropbox app running on this computer?”** to look up a running app by name. WinMon answers locally with the number of matching processes and CPU, working set, and I/O for up to five of them.

When the lookup identifies one verified owner, follow up with **“What can you tell me about that PID?”** WinMon answers locally from its latest process sample, with CPU, GPU, memory, I/O, threads, handles, and start time when available. If Windows has reused the PID, WinMon reports that the owner changed.

Ask **“Are any of my disks getting full?”** to see the free and total space on local fixed drives. WinMon answers on-device and flags drives at 90% used or more.

Ask **“Which services are using my computer the most?”** to rank live Windows service hosts by CPU. You can ask for private memory or process I/O instead. Services that share a host appear together with one measurement.

Ask **“Are there any orphaned dotnet processes?”** to find processes whose parent is no longer running.

Ask **“What ports is Codex listening on?”** to list a running app's listening TCP ports and bound UDP ports, with a count of its other TCP connections. A follow-up such as **“How many connections does PID 34028 have open?”** reads one process. The model chooses this read, so it needs a provider and model that call tools.

Ask **“Is Codex signed?”** to check the digital signature of a running app's processes, the same check as the **Signature** line in Properties. Only the result and publisher are sent, never the file path.

Ask **“What capture rules do I have?”** to list whether automatic captures are on, the wait between captures, and each enabled rule and alert. The reports folder and network probe addresses are not sent.

Ask **“Did my PC shut down unexpectedly this week?”** or **“Any disk errors yesterday?”** to count Windows System log events by category: unexpected shutdowns, hardware (WHEA) errors, disk and file system errors, display driver resets, firmware CPU speed limits, services that stopped unexpectedly, low virtual memory, and Windows update installs and failures. Ask AI sends counts and times only, never event messages. The model chooses this read.

With OpenAI or Claude, you can also phrase port and app lookups your own way, in any language, such as **“who's on 8009?”** or **“how much memory is Codex using right now?”**. App-specific suggestions use `explorer.exe` when no executable is selected.

Open **WinMon data used** beneath an answer to see the snapshot WinMon collected for that turn. While WinMon readings are enabled, follow-ups can reuse snapshots already in the chat. The reply lists the earlier snapshots supplied to the model, with their source and observation time or coverage. Select a link to open the original snapshot. In **Review every time**, **Send data** approves the exact snapshot shown and lets that provider reuse it in the same chat. The review stays open while you read it. WinMon starts a fresh provider timeout when you approve. Turning off access during review cancels the request, and subsequent requests omit snapshots and the answers based on them.

In **Review every time**, WinMon also previews the chat before sending on a reply it wrote itself, such as a list of two incidents’ common metrics.

If a provider stops before finishing, or a reply reaches WinMon’s length limit, the reply ends with a note that it was cut off. Scroll up at any time to read while a reply arrives. WinMon follows the latest text again when you return to the end or send another question.

**WinMon data used** shows which snapshots were automatically approved. Select **Review every time** to resume previews or **Off** to stop sharing WinMon readings. Sending an existing conversation to another cloud provider still requires **Send chat**.

To draft an automatic capture rule, try **“Capture when GPU temperature exceeds 85°C for 20 seconds,”** **“Capture when memory pressure stays above 90% for 30 seconds,”** or **“Capture when CPU usage for editor.exe exceeds 125% for 15 seconds.”** Memory pressure uses the percentage of the commit limit. You can also specify a paging threshold in reads per second. Name the executable for an app CPU rule. Its threshold is a percentage of one logical core. System CPU, CPU temperature, and primary disk latency drafts are also available.

Review the current rule and edit the threshold and duration in the draft card. **Enable rule** saves the edited values. **Discard** closes the draft. If turning on Automatic captures would also activate other enabled conditions, **Open Automatic captures** stages the draft in Preferences for review. CPU temperature captures use the same readings as the Hardware sensors setting.

With **WinMon data** enabled, ask **“Record the next 60 seconds”** or choose it from the top of **Suggestions**. Choose a duration from 1 to 300 seconds. Recording starts when you select **Start recording**, including in Auto mode. Choose **Stop** or close Ask AI during the recording to discard it. WinMon saves the observed readings locally in the configured capture folder and shows the incident ID. Open the recording from **History → Saved incidents**, then use **Explain spike** to analyze a selected moment.

For a conditional recording, ask **"Record an incident if CPU exceeds 90% for 5 seconds within 60 seconds"**. CPU, GPU, memory and commit percentage are supported. The 1–300-second window starts only on approval; the same consecutive-sample rule used by automatic captures decides whether an incident is saved. If the condition never holds, no file is written. This is a one-time recording, not a change to your automatic capture settings.

Ask **"Sample performance for 30 seconds"** or **"Sample PID 42 for 30 seconds"** (1–60 seconds) to collect new readings without saving an incident. PID sampling follows the initially observed lifetime, not a reused PID. To watch one app, name it, as in **"Watch chrome.exe for 30 seconds"**; WinMon follows the processes of that app running when the watch starts. Ask **"Is background collection working?"** to see recorded trend bounds and CPU coverage in the last completed hour, separately for desktop and Background Collection. Coverage does not prove a collector is currently running. Ask **"Show top processes by threads"** or **"Show top processes by handles"** for live rankings. System health reports available temperatures and fan speeds from multiple graphics adapters; the clock belongs to the selected adapter only. Retained history also supports primary/secondary disk temperature and CPU performance-limit or GPU thermal-limit state; the presence of a limit state is not a duration estimate. Use **"Inspect incident #1234ABCD page 2"** with a saved ID to read up to 15 frozen observations at a time, including resource readings, top CPU contributors and known process start/exit counts.

Drag the divider on the panel's left edge to resize it, or focus the divider and use the Left and Right arrow keys. WinMon remembers your chosen width across restarts. If there isn't enough room beside the dashboard, the panel overlays its right edge and fits the available space. Your preferred width returns when there is room. Return from Compact mode to the full window to open the assistant.

**History** in the Ask AI panel lists saved chats by most recent activity. Select a chat to reopen it with its original replies and **WinMon data used** snapshots. WinMon keeps the 100 most recently updated chats on this device. Opening **History** or saving a new reply removes any older chats beyond that limit, including their snapshots. Choose **Delete chat** beside a saved chat, or press **Delete** on its selected row. Deleting the open chat starts a new one. **Clear history** removes all saved chats and resets the open chat. If a saved chat file is damaged, WinMon leaves it out of the list and keeps the others available. Opening a saved chat does not contact a provider. When a follow-up would send prior text to a different cloud provider, WinMon previews that text and any included snapshots, then waits for **Send chat**. In **Review every time**, older snapshots without approval for the current provider also require review before reuse.

## See the app behind the processes

Browsers and other applications often spread their work across many processes. Switch to **Grouped** to bring processes from the same executable together and see their combined CPU, memory and I/O activity. Switch back to **Individual** when you need to investigate a specific process.

Grouped GPU shows the busiest member; grouped memory uses private bytes to avoid counting shared working-set pages repeatedly.

Choose **Tree** to see every process under the one that started it. The selected sort still applies: the busiest branches come first, and each process keeps its own readings. Use the arrow beside a process, or the Left and Right arrow keys on its row, to close and open its branch. A process whose parent has exited is listed at the top level, and a later process with the same PID is never shown as the parent.

The tree always lists every process, so **Top** is unavailable while it shows. Search, **App Only** and **Pinned only** keep the parents of each match in view, and a search opens every branch. Pinned processes stay in their place in the tree; a pinned process that has exited appears only in Individual. History shows executable groups. In a narrow window the tree leaves out the History column to make room for names.

## Find the process you need

Use **Top** immediately left of **Search** to set one list limit for Processes, Services, Connections, and Usage. Choose 5, 10, 15, 20, 50, or **All**. Each tab has its own **Sort by** dropdown and filters.

Search the ranked list by application name, executable name or PID. Turn on **App Only** to focus on processes observed with an application window, and use the **Windowed** / **Background** labels to understand each row. **Not responding** replaces **Windowed** while Windows considers one of the app's windows frozen. In Grouped mode, an executable is an app when any current member has an app window.

Click the **Threads** or **Handles** column heading to rank by that count. Hover over a process name for its publisher metadata and executable path.

**GPU mem** shows how much memory each process holds on the GPU shown in the GPU tile. Click its heading, or choose **GPU memory** in **Sort by**, to see what is filling your graphics card. Some values differ from Task Manager, which can count memory shared between processes more than once. In a narrow window the column is hidden until you sort by it, when it replaces **Handles**. **Most GPU memory** in the GPU details names the largest holder.

Processes, Services and Usage keep units beside the numbers rather than in the column headings. Memory values automatically scale from B through KiB, MiB, GiB and TiB; I/O rates scale from B/s through KB/s, MB/s and larger units. Scaled values use one decimal place. The Services memory heading is **Memory**; its value is private memory. Usage shows **Share** as a percentage and I/O totals in adaptive byte units.

**Pin a process** using the pin beside its name or its row menu. Pinned rows stay above the rankings in pin order and do not count toward the Top N limit. In **Tree** they stay under their parents instead. Turn on **Pinned only** to focus on them. Pins and the Pinned only filter are saved when WinMon closes and restored when it reopens.

<details>
<summary>How pins behave across restarts and history</summary>

Individual processes and executable groups have separate pin lists. An individual pin follows one process lifetime, so an exited or restarted process stays marked exited and a reused PID cannot inherit it. Executable-group pins match new instances of the same executable.

Search and App Only filter both pinned and ranked rows. Pinned processes do not appear twice. Missing historical observations show “Not recorded at this sample”; gaps or uncertain observations show unavailable values. Thread and handle counts show the latest observation at the selected moment.

</details>

Follow the [Chrome grouping and pinning example](example/README.md#keep-an-app-in-view-as-rankings-change).

**Properties** and **Copy details** include file and product versions from the executable metadata, or a missing reading when unavailable. WinMon refreshes cached metadata when it observes a new process lifetime and retries read failures after 30 seconds. Captured history retains the metadata observed at the time. It describes the file read on disk, which can differ from a running image after an update.

For individual processes, **Parent process** names the process that started this one, or says it is no longer running. A later process that received the same PID is never shown as the parent. History shows a missing reading when the compacted sample cannot tell.

For live individual processes, they also read the command line, user account, session, elevation and executable signer in the background. Properties shows a reading message while this runs. The signer describes the file currently on disk, which can differ from the running image after an update; its offline verification does not check current certificate revocation. Publisher is separately labelled as file metadata and is not a verified identity. Denied reads stay unavailable. Grouped and historical views do not read these additional details.

For an eligible live individual process, **More** and its row menu also offer **Suspend**, **Set CPU affinity** and **Efficiency mode**. Suspend asks for confirmation because waiting applications can hang too. WinMon allows one outstanding suspension per process lifetime and offers **Resume** only for suspensions it initiated. A successful Resume balances that one request; the process can remain suspended by another tool. Concurrent suspension changes by other tools cannot be restored exactly. WinMon refuses to suspend itself, critical processes, the desktop compositor or its network service. Before closing or updating, choose **Resume**, **Leave suspended** or cancel closing. Failed cleanup keeps WinMon open for a retry or an explicit decision to leave processes suspended. Crashes or forced termination can leave them suspended.

The affinity dialog selects logical processors for this lifetime only; at least one must remain selected. Processes spanning multiple processor groups cannot be changed. Efficiency mode explicitly enables execution-speed throttling and selects Idle priority; turning it off explicitly disables that throttling and selects Normal priority. Other combinations appear as mixed or unavailable. A failed priority change triggers an attempt to restore the prior throttling setting and reports any rollback failure. Availability depends on Windows support and process permissions; EcoQoS has limited effect on Windows 10. These changes are not saved for the next launch of the target application.

Select a process row to use the accent action bar: **Properties**, **Copy details**, **More**, and **End process** (or **End group**). **More** includes **Open file location** and memory-dump creation for eligible live processes; exiting WinMon waits for a dump in progress to finish. More and the row menu also offer Show in Connections and Show in Usage. Navigation selects the same executable (or exact process lifetime for pathless connections), preserves the captured moment and disables unavailable destinations. It clears restrictive search/App Only/Pinned only controls and changes Top to All only when needed to reveal the target. The same actions, plus pinning, remain available by right-clicking a row. Selection follows the process lifetime even when it falls out of the rankings or is filtered out; a reused PID cannot take over the selection. Group selections follow the executable, and switching between Individual and Grouped clears selection. Process termination retains its confirmation. Available actions depend on the selected process, Windows permissions, and whether you are inspecting history.

To make room, click the chevron at the end of the action bar. The bar slides away and leaves a slim strip with the selection's name; click **Show actions** to bring it back. Processes, Services, Usage and Connections share the choice, and WinMon remembers it.

Hover **Processes**, **Services**, **Usage** or **Connections** for a quick overview of that tab. Beside the activity tabs, the summary changes with the selected view. **Processes** shows the machine's process, thread and handle counts for the moment the table shows, live or captured. **Services** shows total services and how many are running at that moment. **Usage** shows total tracked app groups since the last reset and how many have a process running now. Counts of 100,000 or more are shortened, such as **152K**; hover for exact values. Unavailable service readings show a dash.

## Watch one target in Pop-out Monitor

Right-click a process in **Individual**, an executable in **Grouped**, **Usage**, or **Connections**, an individual service in **Services**, or a startup registration with a resolvable executable path in **Startup Apps**, and choose **Pop-out Monitor**. You can also select a row and choose **More → Pop-out Monitor**, or use the button at the lower left of its Properties dialog. Startup registrations whose executable path cannot be resolved do not offer the action. Opening the same target again brings its window forward. Turn on **Always on top** to keep it in view while you work.

Choose a 2-, 10-, or 30-minute chart range. **Pause view** holds the chart and its peaks while the current readings continue to update. CPU and GPU have separate scales, and the Process I/O chart plots reads as a solid line and writes as a dashed line. Process I/O covers files, network and other devices. History restored from a restart checkpoint shows combined I/O. The optional per-process traffic collector provides receive and send rates across adapters.

The Memory reading shows private committed bytes and their share of the system commit limit. An individual process also shows its resident working set under **In RAM**. GPU identifies the busiest engine and adapter when available. A service sharing a host with other services has no individual utilization readings. [Try the pop-out example](example/README.md#watch-one-app-in-a-pop-out-monitor)

## Follow Windows services and their workers

Choose **Services** beside **Processes** to inspect local Windows services, including stopped services. Expand a service to see its hosting process and observed workers. CPU, private memory and read/write I/O totals follow the **Include worker processes** toggle; each metric row has a CPU history sparkline.

CPU and I/O values and rankings use the same five-second averaging window as Processes. Private memory uses the latest sample; sparklines show individual recorded intervals.

![Services view with an expanded worker tree and a shared host total](example/example_services.png)

*Illustrative service identities and measurements, captured from the native WinMon window.*

Search by service name, display name, process name or PID, filter by status, and sort by CPU, memory, I/O or name when showing all services. Services sharing a host appear under one host total, with no separate resource attribution to each service. Worker relationships are inferred from observed process ancestry.

Each live service shows its startup type after its name: Automatic, Automatic (delayed), Manual or Disabled, and whether a Windows trigger can also start it. **Properties** and **Copy details** include it. The type is refreshed about once a minute, is read-only, and is left out of history because it is a current setting. If Windows denies the reading, Properties shows Unavailable.

**Workers** and **Pinned only** follow **Sort by**, ahead of the status filter. The pinned count appears beside the **Service / process** column heading. Use a service's pin button to keep its host group above the ranked list, without consuming a Top slot or duplicating the group. Pins follow service names through stops and restarts and are saved between launches. **Pinned only** hides unpinned groups; search and status filters still apply. A shared host's pin affects all its current services; expand it to pin or unpin an individual service. Process and worker rows keep their process icons. Pinned names absent from the selected live or captured frame remain saved but do not create placeholder rows.

Services uses the shared limit for unpinned service or host rows. Click a CPU, Memory, I/O or Name column header to change sorting. The **Sort by** dropdown and active-column arrow stay in sync. Search and status filters apply before the limit. Expanded workers do not count against it.

WinMon remembers the Services sort, status filter and **Workers** checkbox between launches, along with the shared Top limit, pins and **Pinned only**. Search and expanded rows last for the current session. Name sorting is available with **All**. Choosing a finite Top limit switches it to CPU sorting.

The selected service stays in the action bar when ranking or filters hide its row. Its status and action targets continue to refresh, including after a host restart. Selecting another row changes the target; historical or unavailable data disables service controls.

The service action bar keeps **Properties** and **Copy details** visible. Open **More** for service controls, process navigation, history, and pop-out monitoring where supported. The row menu also gives access to service controls. Right-clicking selects the row, and the menu keeps its target if the rankings change. Shared-host and process rows disable individual service controls. Both menus apply the same availability checks and confirmations.

**View process** opens the corresponding PID in the process view. **Copy details** copies the selected service or process identity, status, observation time, resource metrics, and associated services/processes, including while inspecting history. Start, Stop and Restart operate on the selected service; Stop and Restart require confirmation, and Windows requests elevation when needed. Service controls are disabled while inspecting history. Service history retains up to two minutes, subject to a separate memory bound; older service captures are unavailable. Driver services are outside this view.

## See which apps have network connections

WinMon remembers the selected activity tab (Processes, Services, Usage or Connections) between launches, including when the activity panel is collapsed or the app starts in Compact view.

Choose **Connections** for an app-first view of TCP connections and UDP endpoints. Instances of the same executable share one row; processes with unavailable executable paths stay separate. Open **Properties** for the complete endpoint list. Choose **Top** and rank by **Receive/s**, **Send/s**, **TCP count**, **UDP count**, **Received** or **Sent**, or choose **All**. Pin apps to keep them above the ranked rows without using a Top slot. **Pinned only** and **App Only** filter the list, and search matches names, PIDs, endpoints and observed traffic flow addresses. Pins, ranking, Top and filters are remembered; search lasts for the current session. TCP and UDP endpoints are always included.

![WinMon Connections view showing executable rows, receive and send rates, traffic history and endpoint counts](example/example_connections.png)

*Illustrative endpoints and traffic measurements; the example does not require installing the optional monitoring service.*

The main table shows app identity, separate receive/send rates when enabled, and TCP/UDP counts. The traffic-period dropdown sits at the end of the filter bar, after Pinned only, with abbreviated minute labels. Received and Sent sorts rank by bytes for that period, with unavailable totals last. Long app names are shortened with their full text available on hover. The action bar shows app identity and cumulative received/sent totals. Rates stay in the table; full traffic details remain in the summary tooltip, Properties and copied details. Connections remains available when traffic monitoring is off: traffic ranking is disabled with an explanation, and saved throughput choices temporarily display **TCP count** instead. The saved choice returns when monitoring is enabled. When monitoring is off in the live desktop view, a setup strip above the list explains app download/upload rates. Its **Enable monitoring…** button opens Preferences → Process traffic without enabling it automatically. The strip disappears when monitoring is enabled or viewing Capture history. Store builds omit it because the optional service is unsupported. Local and remote endpoints and their states are in Properties. The **TCP · UDP** totals beside the activity tabs describe all available endpoints at the displayed live or captured moment, independently of filters and Top. Available traffic summaries cover all observed processes and protocols, rather than the selected adapter or filtered rows. TCP/UDP counts and history byte totals share a single row beside the tabs, without live rates.

Select an app for **Properties**, **Copy details**, or **More → Show in Processes**. Properties includes the local and remote endpoints, executable path, protocols, states and available traffic totals, with rates and bytes for each connection when process traffic monitoring is on. Right-click an app and choose **Copy traffic history** for its totals, a timeline and its busiest remote IP addresses over the selected traffic period. Address totals are minimums, because traffic before WinMon first saw a connection is not counted. With **Since start**, the copy covers the history WinMon still holds, so its totals can be lower than the row's. A known executable group opens Grouped Processes. A row without an executable path opens its owning PID. Navigation preserves the selected live or captured moment and validates the process lifetime.

**Capture** shows the endpoints and app traffic recorded with the selected resource sample. Endpoint collection continues while other tabs are visible. A combined 100,000-entry budget for endpoints, owner metadata and traffic readings can shorten connection history on busy systems. When it does, the oldest captures keep their per-process traffic counters, without endpoints, so traffic periods still reach back. Enable **Preferences → History → Keep history across restarts** to checkpoint retained endpoints and traffic observations. Live traffic counters start a new session when you reopen WinMon. Samples without retained connection data show unavailable history. Traffic rates reflect the delayed measurement window for the selected sample.

Endpoint lists require no administrator rights, background service or driver. UDP shows local endpoints only; TCP listeners have no remote peer. Counts describe endpoints, not traffic volume. If Windows denies a table read, the view reports unavailable or partial readings rather than treating the failure as zero connections.

Optional **per-process network monitoring** adds received/sent rates and traffic-history sparklines to app rows, plus observed byte totals to selection and copied details. App traffic combines TCP and UDP across the executable's processes; rates describe the app rather than individual sockets. An app with traffic but no open endpoints still gets a row, showing its traffic with no connection counts. Network traffic rates throughout the gauges, charts, snapshots and Connections use decimal **KB/s, MB/s or GB/s**; adapter link speeds retain **Mbps/Gbps**. The tab summary shows **TCP · UDP · History: ↓ received | ↑ sent**, with the selected traffic period in its tooltip. The Connections totals tooltip explains that rates use a delayed, provisional five-second window, normally ending three seconds behind the current time; delivery delay can still make them incomplete. A lifetime's first observation establishes its byte baseline, so totals exclude counters already present at that observation. Known exited members retain their observed totals. Collection gaps keep totals visibly incomplete and suppress affected rates until a fresh window is available. Unavailable readings show dashes. Expired process-ID history rolls over without interrupting current traffic rates. Filtering does not reset totals; disabling/re-enabling or starting a new WinMon run does. Traffic history is retained with connection observations in memory; Connections CSV exports endpoints; Process network traffic exports observed lifetime counters and rates separately. See the setup instructions below for signed service setup and the [remaining native acceptance gates](design/PER-PROCESS-NETWORK-IMPLEMENTATION.md).

The traffic period offers **Last 1 min**, **Last 5 min** (default), **Last 30 min** and **Since start**. Received and Sent columns show observed bytes for that period; History plots combined receive/send traffic. Overall header totals ignore search, pins and Top. An ≈ prefix identifies incomplete coverage; hover for the recorded duration. Localhost endpoints are included. The period is remembered, and Capture ends the trace at the selected moment.

Signed desktop installers offer an unchecked **Install and enable per-process network monitoring** option. Selecting it runs service setup after WinMon is installed and enables monitoring for the installing user. A new service installation requires administrator approval. If approval is cancelled or setup fails, WinMon remains installed and you can retry in Preferences → Process traffic. The service remains separately removable.

When **Monitor network traffic by process** is enabled under **Preferences → Process traffic**, WinMon uses the current Windows account's traffic on a standard launch. Run WinMon as administrator to also include LocalSystem and other service accounts. With an older network service, startup can continue with account-scoped traffic until you update the service through **Repair**. WinMon keeps host-wide readings in memory for the elevated session and excludes them from restart history and automatic capture reports. An explicit export can still include captured traffic.

Preferences → Process traffic also offers optional **per-process network monitoring** in signed desktop builds. Save the enabled setting to install an administrator-protected Windows service with one UAC approval. Compatible authorized installations are reused without UAC; later launches never prompt automatically. When startup or live collection is interrupted, WinMon retries the installed service every five seconds after disconnecting, without elevation. Recovery preserves observed session totals, marks gaps incomplete and waits for fresh rate readings; traffic missed during a gap cannot be recovered. An incompatible service version still needs **Repair**. Disabling releases this app's collection without elevation and leaves the shared service installed. **Repair** and **Remove network monitoring service…** are explicit maintenance actions which can require approval. Removal affects every user and is also available in Windows Installed apps as **WinMon Network Monitoring Service**, independently of a portable or per-user WinMon copy. Unsigned development builds cannot install it, and Microsoft Store builds do not offer it. Connections shows live process/executable rates and observed session totals when collection is available. See the [native acceptance checklist](design/PER-PROCESS-NETWORK-IMPLEMENTATION.md) for validation status.

## See what used your PC this session

Choose **Usage** beside **Processes** and **Services** to see each app's total **CPU time**, **I/O** and **GPU time** since WinMon started, including apps that have already exited. Rows group processes by executable, like **Grouped**, and show how many processes each app ran and when it was last active.

**Share** compares an app's CPU time with all the time the machine was busy. **Not attributed** at the bottom holds busy time WinMon could not assign to an app, such as processes that started and exited between samples. Rank by any column, search by name or path, turn on **App Only**, and use **Copy** for a plain-text report. **Reset** starts the totals again from now.

Select an app for **Properties** and **Copy details**. Use **More** for **Open File Location**, **Show in Processes**, or **Pop-out Monitor** when available. **Show in Processes** opens a running app’s group in Live or selects an exited app’s last active moment in Capture while that moment is still retained. Live totals continue across in-app updates and are cleared when WinMon exits. In Capture mode, Usage sums complete recorded intervals over the chart range ending at the selected sample. Its notice gives the actual start and end and identifies partial coverage. Copy, Properties and Usage CSV follow this period. Period CSV adds `until_utc` and `coverage_complete`. Reset is available only in Live. Period observations have a separate 500,000-entry memory budget and can be restored with saved history.

![WinMon Usage view showing session CPU time, I/O, GPU time and app rankings](example/example_usage.png)

### Usage over longer periods

In Usage, set **Period** to **Last 12 hours** or **Last 24 hours** to rank apps up to the last completed minute, including time before WinMon was last restarted. The line below the table shows how many minutes were recorded. These periods hold CPU time, I/O and GPU time per app, so **Share**, **Processes** and **Not attributed** show a dash. WinMon saves them about every five minutes and on exit in `usage-rolling.json.gz` beside settings, and keeps one day.

For calendar periods, choose **Day**, **7 days** or **30 days**, then the ending date. Day covers that calendar date. The longer periods include the ending date and the preceding 6 or 29 days. Select different ending dates to compare periods. **Session** restores the live session view. Chart Capture selects the recent recorded period. Return to **Live** before changing the calendar scope.

Desktop WinMon records up to 35 calendar days of observed CPU time, process I/O and GPU time in `usage-history.json` beside settings. It records while running, including while hidden, and checkpoints about once a minute plus normal exit, update exit and session end. Activity before the first run, while WinMon is closed, or during a collection gap is absent. An unexpected exit can lose activity since the last checkpoint. The archive keeps its initial time zone and accounts for midnight and daylight-saving transitions. The desktop date picker and the CLI default ending date follow that zone when the computer changes zones. Checkpoints stay on their usual cadence when the system clock is corrected. It is independent of recent chart retention and **Keep history across restarts**. The footer states observed seconds and archive time zone. Process counts over several days sum daily lifetime observations, and current running counts are unavailable. Session Reset leaves this archive intact. Copy and Usage CSV export use the selected calendar period. Calendar CSV labels daily lifetime observations and leaves running-process counts blank.

The local archive contains executable paths and app metadata. WinMon preserves an unreadable archive and reports the problem in Usage. Close WinMon before copying, backing up or removing `usage-history.json`. Removing it starts a new archive on the next launch. Portable copies keep it beside `settings.json`. The file has a 32 MiB cap. A failed or oversized checkpoint preserves the prior complete file.

The CLI can also [read the desktop archive](CLI.md#read-the-desktop-usage-archive).

### Find slow memory growth

**Tools → Memory growth** lists running processes whose private memory kept climbing, largest rise first. Each line gives the process ID, the typical memory near the start and end of the period, the rise and the hours between them. While there are any, the live **Usage** tab shows how many below the table.

WinMon checks memory once a minute and keeps the lowest value of each hour for up to 168 recorded hours (7 days), so short peaks do not count. A process appears after about 14 recorded hours, once it has risen steadily by at least 100 MiB and 25%. One sudden jump, or memory that is given back along the way, does not count. Growth is not always a fault: a cache that is still filling looks the same as a leak. Restarting the app frees the memory, and a process leaves the list a few minutes after it exits.

The hourly values are in `memory-growth.json.gz` beside settings, saved about once an hour and on exit, so they continue after WinMon restarts. Hours when WinMon was closed are absent. If the file cannot be read, WinMon keeps it, stops saving, and says so in the window. To start again, close WinMon and delete the file.

## Export readings as CSV

In Full view, choose **File → Export CSV…**. The dialog starts with Processes, Services, Connections or Usage according to the active tab, and also offers resource history. Resource, process, service and connection exports can use all retained history or the current chart range. Live Usage totals cover the period since WinMon started or you last pressed Reset. While inspecting Capture, Usage exports cover the recorded period ending at the selected moment, using the chart-range duration. A normal Windows Save dialog lets you choose the destination.

CSV columns use stable English identifiers, UTC timestamps, invariant numbers and raw units such as bytes and bytes per second. Blank cells mean a reading was unavailable. Resource history includes gap rows. Process samples contain **retained observations**, not every process in every interval: WinMon omits many idle entries to limit memory, and their I/O includes files, network and devices. The last column, `gpu_memory_bytes`, is the memory each process uses on the GPU shown in the GPU tile. Usage totals include exited apps and a Not attributed row. Services export includes service names, numeric SCM states and host readings; shared services repeat host metrics, so do not sum those rows. Worker processes are excluded. Services history follows configured retention within a 120,000-observation budget, so busy systems can retain less. Connections export includes individual TCP/UDP endpoints and owners, regardless of the displayed grouping or filters, with availability flags for each address family. The separate Process network traffic export records one row per process lifetime per sample, including lifetimes without endpoints, with cumulative received/sent bytes, delayed receive/send rates and numeric ProcessNetworkQuality flags. Do not sum cumulative totals across samples. Unavailable rates are blank, and a missing traffic frame has an unavailable flag and blank counters. Both exports use bounded in-memory history. Empty or unavailable service/connection captures have a timestamp and availability flags with blank observation fields. Files are saved locally and may contain service names, network addresses, process names and executable paths; WinMon never uploads them. Export needs no administrator rights.

## Review startup apps

The **Startup Apps** tab lists Run and RunOnce entries, Startup folders (excluding desktop.ini), scheduled tasks that run at sign-in or startup, and packaged startup apps, with executable description and publisher metadata when available. Search (names and publishers) and the **Status** filter (All, Enabled, Disabled, Unknown) narrow the list together; the filter choice is restored when WinMon reopens. Every matching entry is shown in alphabetical order. The subheader counts matching entries by state and marks the count partial if a Startup location could not be read. **Starts from** names each entry's source, and a line under the subheader names any source that could not be fully read.

Windows runs many scheduled tasks for itself. Select **Windows tasks** to list them too. Without administrator rights, Windows may leave out some scheduled tasks. RunOnce entries run once at the next sign-in and then disappear.

The Status column shows Enabled or Disabled when WinMon recognizes Windows' startup approval record; unfamiliar records show Unknown. **Refresh** is in the subheader; **Properties** and **Copy details** are in the action bar and row menu. **More → Change in Windows** opens Windows Startup settings, even without a selection, where you can change the state; return to WinMon to refresh it. Use Task Scheduler to change a scheduled task.

WinMon records each exactly matched app's CPU time and process I/O during its first two minutes. Earlier sign-in activity and per-app boot delay are not measured. Packaged startup tasks and scheduled tasks are not yet covered.

## Catch the spike—even after it passes

| To do this | Start here |
| --- | --- |
| Find a spike from the past seven days, if trend recording was enabled | **History → Longer trends**; select a minute or peak mark. |
| See which processes were active near a retained spike | **Open detailed history**, then choose a resource and **Find peak**. |
| Compare activity before and after a moment | Select it in History and open **Compare periods**. |
| Keep the evidence | Select a moment in History and choose **Save incident…**. |
| Capture a future spike automatically | [Set an automatic capture rule](#automatic-captures). |
| Know when a drive runs low, an app exits or a service stops | [Set an alert](#get-an-alert-without-a-capture). |
| See recent crashes, shutdowns and disk errors | **History → Reliability**; choose **Last 7 days** or **Last 30 days**. |

### Check reliability

Open **History → Reliability** to list app crashes, apps that stopped responding, unexpected shutdowns, and disk and file system errors, newest first. WinMon reads them from the Windows Application and System logs when you open the tab, change the period or click **Refresh**, and stores nothing.

Windows keeps only as many events as its logs have room for. The line above the list says when a log doesn't reach back to the start of the period, couldn't be read, or held more events than WinMon reads. An empty list means nothing was found in the records read. Windows records an unexpected shutdown when it next starts, so that is the time shown.

### Read longer trends

Open **History → Longer trends** and choose **Last 24 hours** or **Last 7 days**. WinMon remembers the range across restarts. The line shows observed one-minute averages. Peak marks show the highest recorded reading when a brief spike would otherwise blend into the average. Select a minute with the mouse, arrow keys, or Earlier/Later buttons to see its values, peak time and coverage. Network shows separate download and upload peaks. Click a peak mark to open details for that direction, or select a minute to use its higher peak. The chart stays frozen until you click **Refresh**.

**Export CSV** saves the selected source and range as one row per minute and resource, with the average, minimum, maximum, peak time, observed seconds and device. Temperatures and thermal limits have no average, because WinMon keeps only their minute extremes. Minutes without readings have no row. A minute that spans a device or clock change has blank readings and a reason in the `break` column. Network probe results are not included.

To investigate lag, enable **Record network latency** under **Preferences → Monitored devices → Network** and enter up to three hostnames or IP addresses. WinMon rotates through the targets, scheduling at most one ICMP echo every five seconds overall. Each echo has a one-second reply deadline. Probes use Windows routing, while the traffic chart uses the selected adapter.

Select **Network** in **Detailed history** to see the latest nearby probe and its observation time. Diamonds mark recorded timeouts. In **Longer trends → Network**, ticks identify minutes with timeouts. Select a minute to see each target's average and peak reply time, replies, timeouts, and unavailable attempts alongside traffic. Unavailable attempts include name-resolution or routing failures. Minutes without recorded attempts have no probe summary. Turning off recording stops new probes and keeps the existing history within its retention limits.

**Physical memory used** shows RAM in use. **Commit utilization** shows committed memory as a percentage of the commit limit. **Paging reads / sec** shows how often Windows read from disk to resolve page faults. Each series has its own coverage, so a missing paging reading leaves a gap even when memory use was recorded.

**Open detailed history** jumps to the exact peak while that reading is retained. If it has rolled out of History, **Find saved incident** looks for an automatic capture in the configured capture folder that includes the same observation. When it finds one, History opens the incident at the peak with its recorded process contributors. Older trend archives retain the averages they recorded, so detail navigation for those minutes still opens a valid sample near the midpoint when available.

Select **Primary disk · Average response** or **Second disk · Average response** to investigate slow I/O. The graph shows milliseconds per transfer as reported by Windows. Its line weights the sampled response-time readings by observed time, and its peak marks show the highest sampled reading each minute. Missing readings leave gaps. The disk activity view provides throughput and active-time context. Process I/O in the incident covers all drives and devices.

WinMon records trends only while it runs, including minimized to the tray. Sleep, closed-app time and unavailable resources leave gaps; averages can hide brief spikes. Device and clock changes are marked rather than joined into a misleading line. Preferences → History → **Keep 7 days of resource trends** controls new recording. Turning it off keeps existing data; **Clear resource trends** removes this archive after confirmation without resetting Usage totals. The archive contains resource averages and device labels, and is stored beside settings (beside the executable in portable mode). It installs no service and cannot backfill earlier days.

### Background collection

In the signed desktop installation, open **Preferences → Background collection**, select **Collect resource trends when WinMon is closed**, and save. Setup requires administrator approval. The optional Windows service records seven days of machine resource trends, including after sign-out, and one hour of recent resource readings at two-second resolution. Microsoft Store builds do not offer this service.

Open **History → Longer trends** and set **History source** to **This computer** to review its readings. On startup, WinMon also fills missing periods in recent charts from the service, up to your selected retention and the service's one-hour limit. A catch-up read shortly after sampling starts recovers trailing checkpoint readings. Existing desktop observations take precedence where they overlap.

Ask AI can compare primary-disk latency and paging reads captured while WinMon was closed. If an older collector has gaps for these counters, use **Repair** in **Background collection** with a current WinMon build. Existing readings are retained and the counters are recorded from that point forward.

Background samples also carry CPU, GPU and disk temperatures, CPU and GPU limits and the CPU fan. CPU temperature and fans need the hardware sensor service; the collector records without it and reconnects about once a minute. **Longer trends** shows the CPU fan as **CPU fan**.

With the network service installed, the collector also records hourly bytes received and sent per app for seven days. Each Windows account can read only its own apps; system processes and other accounts are visible only to an elevated administrator. To see it, open **Connections** and choose **Last 12 hours**, **Last 24 hours** or **Last 7 days** under **Background** in the traffic-period dropdown. The list shows bytes received and sent, each app's share and hourly bars (six-hour bars for seven days). A line above it says how much of the period was recorded, and a strip offers setup if a service is missing. These periods also cover time when WinMon was open. You can also ask Ask AI, for example **"Which apps used the most network in the last 3 hours?"**, **"…overnight?"** or **"…while WinMon was closed?"**, or use the MCP tool `get_background_app_traffic`. The latest five minutes may not be saved yet.

Background resource samples cannot identify processes, reconstruct Usage totals or list connections. Unsupported counters, sleep and interrupted collection remain gaps. Check the last reading and service status in Preferences if history is missing; use **Repair** when the service needs attention.

Disabling collection retains recorded history within its retention windows. **Clear background history** deletes trend, recent and app traffic history, including temporary snapshots from interrupted writes. Removal offers a choice to keep or delete history. If a recent-history file is rejected, it is preserved and a save error is reported; clear background history to allow recording to resume.

The signed desktop installer offers **Background collection: Collect resource history when WinMon is closed**, unchecked by default. Selecting it installs and enables the service with administrator approval. Leaving it unchecked keeps any existing service and history unchanged. If setup fails, WinMon still installs; retry in **Preferences → Background collection**.

Changes in Preferences take effect when you press **Save**, which shows **Saving…** while WinMon verifies that collection has started. If setup fails, the dialog shows its error details and keeps your choice for retry. Re-enabling the same signed collector starts the existing installation instead of reinstalling it. **Repair** can replace an old protected developer-test collector with the signed version, retaining recorded history and a backup of the old installation.

After an in-app update, required network, hardware sensor and background collection service updates share one administrator approval. Declining it skips the group; compatible installed services continue to be used. Individual installation and repair in Preferences still request their own approval.

The signed desktop uninstaller offers to remove WinMon services, selected by default, with one administrator approval. Service removal affects all Windows users and other WinMon copies. Background history is kept unless you select **Delete recorded background history**. PawnIO, user preferences and desktop session history are kept. If cleanup fails or approval is declined, uninstall still finishes and reports the affected components.

### Inspect recent history

In Full view, choose **History** at the upper right of the chart or **View → History**. Choose a resource and **Find peak**, or click the timeline to inspect a moment. Open **Compare periods** to see what changed around that selection.

The **Compare periods** tab uses three adjacent windows: Before is −15 to −5 seconds, During is −5 to +5 seconds, and After is +5 to +15 seconds. Each window includes its start and excludes its end. Resource and process values are arithmetic means of valid retained observations, with sample counts in parentheses. The process table shows up to 10 lifetimes ranked by absolute During minus Before change; positive and negative changes are both included. Processes without a comparable baseline follow those with a measured change.

Missing, compacted or unavailable observations are not zero, and gaps are not interpolated. Counts can differ between periods and processes; these are observed sample means, not complete time-weighted measurements. Near the end of the recording, After may be partial or unavailable until you Refresh. **Selected moment** retains the original contributor table. Network process values use retained receive + send rates across all adapters; disk process values use all process I/O, not physical-disk attribution. Changes are clues, not a diagnosis of the slowdown.

History opens with a frozen copy of the retained recording, initially at the CPU peak. Use Left/Right and Home/End to navigate observations. The process table ranks contributors for the selected resource; network uses retained receive + send rates across all adapters, and process I/O is not physical-disk attribution. Observed starts/stops require complete adjacent inventories without collection gaps. Monitoring continues while the window stays frozen; **Refresh** in the upper-right loads the latest recording and preserves the selected resource and moment when still retained.

![History investigation at the recorded CPU peak](example/example_history.png)

Choose **Pause view** at the left of the chart footer to hold the chart and activity pane at the latest recorded moment. The footer shows **Paused at** with that timestamp. Click a chart point to review its resource readings and activity. **Reviewing** shows the selected timestamp separately from the pause time so you can compare nearby events. Recording and the top readouts stay live. Choose **Resume live** in the same spot to return to the rolling chart. The range buttons stay at the right of the footer, below the time axis.

![WinMon historical capture showing interval resource readings and the process table at the selected time](example/example_snapshot.png)

The **Reviewing** card shows recorded details beneath the main readings. CPU and GPU show clock speed and temperature, memory shows used and total RAM, and disks show throughput. Network shows receive above send. If an interval has only one of the clock or temperature readings, the card shows that reading on its own.

Press **F8** anywhere in the dashboard to pause or resume. Use **Left / Right** on the chart to step through samples or **Home** to jump to the oldest visible sample. Choose **Resume live** in the chart footer or capture card, or press **End** on the chart or **Escape** to resume live updates in the chart and activity pane.

**Copy capture** copies the selected moment’s resource summary, displayed process rows and recorded connection groups as plain text. Capture mode groups processes by executable and limits each section to 10 apps; a triggering app outside the top 10 stays included. Connection details include up to five connections per app, ranked by receive + send rate, with omitted counts. Paths and app traffic totals for the selected period are included, with coverage warnings. Pins do not add extra capture rows. Live Top and grouping choices return when leaving Capture mode. Search and ranking choices still apply. Reports include timestamp/time zone, measurement scope, units, unavailable readings and coverage notes. When Services or Usage is active, the report also appends that view using its current filters and Top selection. Services include host/worker scope and shared-host attribution; Usage includes its selected period and coverage. Copying keeps the capture open; expired samples cannot be copied and missing connection history is never replaced by live endpoints.

History defaults to 30 minutes for new installations, with configurable retention up to 60 minutes. Existing saved retention choices are preserved. Available history can be shorter on busy systems. By default it is cleared when WinMon exits, except across an in-app update.

Turn on **Keep history across restarts** under Preferences → History to checkpoint recent resource, process, service, connection, traffic and period Usage history on this device. WinMon checkpoints about once a minute while sampling and saves again on normal exit or Windows sign-out. Reopening WinMon restores only samples still within the selected retention period, even after a reboot. Live Usage totals start fresh; recorded period Usage remains available for restored captures. Live traffic starts a new session and never continues restored counters. After an unexpected exit, readings collected since the last successful checkpoint may be missing.

In Capture mode, a shared coverage line above the activity table shows the active view's actual retained span and whether the selected moment was recorded. Hover it for all four views' bounds, configured limits and restart behavior. A retained span can contain gaps; memory limits and unavailable selected observations remain explicit.

### Save and reopen an incident

Select a point in History and click **Save incident…**. The dialog shows that moment and offers **±30 seconds** (the default), **±1 minute**, **±5 minutes**, or **Entire recording**. Edit the file name and use **Change…** next to the location to choose a different folder, then click **Save**. A shorter export includes whichever observations are available on each side of the selected point. Exporting leaves History retention intact.

Use **File → Open incident…** or the History window’s **Open incident…** action to replace the History window’s recording while live sampling continues. **Refresh** returns to retained live history.

The compressed `.wmincident` file includes resource/process readings, app traffic, observed starts/stops, Windows events in the exported span, the selected resource and the selected moment. Files include process names, executable paths and saved Windows event messages; review them before sharing. Socket endpoints, service inventories and live Usage totals are excluded. The limits are 64 MiB compressed and 256 MiB decoded. A save that exceeds a limit leaves an existing destination intact.

The Events pane stays beside process contributors and Compare periods. Opening or refreshing live History reads up to 250 of the newest selected events from each of the Application and System logs for the frozen recording span. The read has a five-second budget. The coverage line identifies unreadable, incomplete or timed-out logs. Severity markers use shapes as well as color. Use Ctrl+Left/Right on the timeline to step between event markers, or select an event in the list. Select a marker or event to jump to the nearest observation within two seconds; otherwise it is shown between observations. The list follows the same 15-second before/after selection window as Compare periods. Clock jumps can make event positions approximate. A crash links to a retained process only when its PID and creation time both match. Opening an incident uses only its saved events and coverage, including unknown coverage in older files; Refresh returns to live history and queries local logs again. These events give timing context and do not establish causation.
Network process rankings and comparisons use the service's delayed, provisional receive + send rates. These cover all adapters and can differ from the selected adapter's system graph. Missing, warming-up, incomplete, discontinuous or unavailable traffic stays unavailable, rather than using CPU or zero. The optional per-app network service must have been recording during the incident.

### Automatic captures

To catch a future spike, enable **Automatic captures** in Preferences, add a rule, and select **Save**. When the rule fires, open **History → Saved incidents** to inspect the recording. The sections below explain rule choices, saved reports and optional disk tracing.

#### Set capture rules

Open **Preferences → Automatic captures** or choose **Auto Captures → Automatic capture settings…** in the chart toolbar. Turn on **Automatic captures**, configure the rules you want, and select **Save**. **Built-in triggers** includes a machine-wide CPU rule, such as **CPU above 90% for 10 s**, and **Any one process**, which measures a process's CPU use as a percentage of one logical processor. A rule waits for its cooldown and for the reading to drop clearly below its threshold before it captures again.

- **Capture activity from a specific app or service.** In **Apps, services and probes**, select **Add rule**. Choose the target type and enter an exact executable name (with or without `.exe`), an absolute executable path, or a Windows service name such as `wuauserv`. Choose a metric and set its threshold and duration. Select **Add to list**, repeat for any additional rules, then select **Save**. Each metric supports up to eight targets. Name matching ignores case and combines matching processes. CPU uses percent of one logical processor, memory uses private MiB, and network uses MB/s in the busier receive or send direction. Network rules need per-app monitoring with usable coverage. Service rules include observed workers and skip shared service hosts. Use **Edit rule** beside a rule to change or remove it. **Report options** sets the cooldown duration, which applies separately to each rule.
- **Capture sustained disk latency.** In **Built-in triggers**, enable a drive's **Average response** rule and set the threshold in milliseconds and a duration. Missing readings and volume changes interrupt the sustained measurement. Reports show the measured peak and rank process-wide I/O for context.
- **Capture sustained memory pressure.** In **Built-in triggers**, enable **Commit utilization** (percentage of the commit limit) or **Paging reads / sec** (disk read operations that resolve hard page faults). Set the threshold and how many consecutive seconds the reading must exceed it. Missing readings interrupt the run.
- **Capture an app that freezes.** At the end of **Built-in triggers**, enable **App not responding** and set a duration. Windows marks a window as not responding after it has handled no input for about five seconds, and the duration counts from then. With the default 3 seconds, a capture starts about 8 seconds into a freeze, and shorter stalls are not detected. The report, chart marker and notification name the app. Apps you suspend in WinMon do not count. WinMon 6.4.8 and earlier cannot open an incident saved by this rule.
- **Capture network lag for one target.** Enable **Record network latency** and add the target under **Monitored devices → Network**. In **Automatic captures → Apps, services and probes**, add a **Network probe** rule for that hostname or IP address. Choose **Latency** and set a threshold in milliseconds, or choose **Probe timeout**. Set how many consecutive probes for that target must qualify. Other targets and the samples between probes do not contribute. An unavailable result breaks either run, and a timeout breaks a latency run. The matching trigger and its target are saved in the incident.
- **Capture sustained heat or a performance limit.** In **Built-in triggers**, enable a temperature rule for CPU, GPU or a configured drive. Set its threshold in Celsius, regardless of the display unit, and set how long the reading must stay at or above it. CPU temperature needs a usable reading from the hardware sensor service. CPU performance-limit and GPU thermal-limit rules use the time the limit stays active. Missing readings and sensor changes reset the duration.

#### Get an alert without a capture

- **Make a rule notify only.** Select **Alert only** beside a built-in trigger, or in the rule editor for an app, service or probe. When the rule fires, WinMon shows a notification and saves no report, incident or chart marker.
- **Watch for low disk space.** In **Alerts**, enable the primary or second drive and set the free space in GiB and a duration. The alert appears once and can repeat only after free space has risen at least 10% above that limit.
- **Watch for an app exiting or a service stopping.** In **Alerts**, choose the type, enter the executable name or path or the Windows service name, set how long it must stay closed or stopped, and select **Add alert**. WinMon must see it running first, so something that was already closed does not alert. A restart within the duration does not alert either. Each type supports up to eight entries.

The wait in **Report options** also applies to alerts. If an app exits again during that wait and stays closed, the alert appears when the wait ends. Gaps in sampling and unreadable process or service lists never count as an exit or a stop. Alerts always notify, even when **Show a notification when a capture is saved** is off. Windows can hide notifications, for example during Do not disturb, so **Auto Captures** in the chart toolbar lists the last ten alerts since WinMon started. Alerts are checked only while WinMon is running and **Turn on automatic captures and alerts** is selected.

#### Find saved captures

Sampling gaps restart the sustained-duration count. When a rule fires, WinMon marks the moment with a triangle in the resource's color and saves a text report immediately. It also saves a matching `.wmincident` with up to 30 seconds before and 15 seconds after the trigger. If you exit during those 15 seconds, WinMon saves the observations collected so far. During Windows sign-out it attempts the same save within its shutdown deadline. Copy the incident to another folder to keep it beyond the newest 200 captures.

Open **History → Saved incidents** to browse up to 200 bundles in the configured automatic capture folder. Select one to see its recorded time, metric or trigger, target when available, and saved event coverage. Press **Enter** or choose **Open detailed history** to jump to the saved selection. Use **Refresh** to rescan the folder and **Open incident…** for files elsewhere.

#### Trace volume I/O

To attribute requests on a slow volume, enable **Trace volume I/O during disk incidents** in **Preferences → Automatic captures → Report options** and run desktop WinMon as administrator. An automatic disk activity or average-response trigger starts a trace for its primary or secondary volume. The trace records up to eight seconds after it starts. Reopen the saved incident and choose **Volume I/O** for the issuing processes, completed read and write totals, and the share of observed requests and bytes that could be attributed. The same tab shows when capture was unavailable or shortened.

The trace supports a drive letter mapped to a single disk extent. It counts completed physical reads and writes within that extent. The coverage summary shows requests crossing its boundary and events lost by Windows. Lost trace events cause WinMon to withhold process attribution for that recording. The comparison table in History continues to show process-wide I/O.

#### Read reports and markers

The chart toolbar shows **Auto Captures** beside **History** while capture rules are enabled or captures are available. Choose it to open the captures menu.

Click a marker, or choose a capture from **Auto Captures** in the chart header, to open Capture mode at the peak; **Ctrl+Left** and **Ctrl+Right** step between captures. The capture card names the rule and offers **Open report**. Once a peak leaves history, its marker opens the saved report instead. Reports and incidents go to `%LOCALAPPDATA%\WinMon\Captures` (or a `Captures` folder beside a portable copy) unless you choose another folder. Closing WinMon or restarting for an in-app update waits for pending capture writes.

Automatic reports include top 10 executable groups ranked by the triggering resource and top 10 connection groups ranked by combined observed receive/send rate, without view search or app filters. Each app includes up to five connections with omitted counts, executable paths and observed app traffic totals for the five-minute period ending at the peak. An Any one process trigger remains included even if it falls outside the process limit. Disk and network reports identify process readings as total I/O because Windows does not break these counters down by drive or adapter. Connection sections include observed local/remote endpoints, protocols, TCP state where available and app traffic. App traffic spans all adapters and protocols, so it need not match the selected-adapter trigger. Without traffic monitoring or retained connection history, the report explains what is unavailable. A notification for each capture is optional.

With a service that supports endpoint traffic, reports also include receive/send rates and observed byte totals per process-lifetime endpoint pair. Rates use the service's delayed five-second window; totals start at the monitoring baseline and do not recover traffic from before monitoring began. UDP entries describe observed peer flows. Endpoint-pair totals can combine successive TCP socket sessions that reused the same addresses and ports; they do not establish exact connection duration. Older services still provide app traffic, with endpoint traffic explicitly unavailable. Collection and history limits can omit endpoint detail while app totals remain available. Reports contain network addresses, so review them before sharing.

## Make it yours

On the **Theme & Charts** tab under **Preferences → Appearance**, choose System, Light, Dark or an additional appearance and select a chart palette. Changing appearance selects its matching palette while you are using Classic or the previous appearance's matching palette. Once you choose another palette, it stays selected through appearance changes.

The chart preview combines the selected theme and palette before you save. Every chart palette shows seven swatches in the same order as the editor. Palettes adapt their lightness for readable charts and labels. Colorblind, Signal, high-contrast, Copper and Gunmetal distinguish resources under simulated red-green and blue-yellow color blindness; Colorblind also uses distinct line patterns. See the gallery to compare Neon, Arcade and Tropical.

Open **Preferences → Appearance → Custom palettes** to see your named palettes. Choose **New palette…** or **Edit…** to set a name, six resource colors, and the Focus temperature color. Use the swatches or `#RRGGBB` fields to edit colors. **Copy from palette…** copies colors from a built-in or custom palette, and **Undo palette copy** restores the previous colors. The editor shows adjusted colors when the current appearance needs them. Choose **Done** to update your draft and **Save** to apply Preferences. The row menu includes **Use for charts**, **Duplicate…**, **Export palette…**, and **Delete…**. On **Theme & Charts**, turn on **Preview CPU Focus** to see the temperature trace for the selected palette.

Use **Import…** to add one or more palettes from a WinMon palette file. The confirmation shows the names that will be added. If a name is already in use, WinMon adds a numerical suffix. **Export palette…** and **Export all…** write portable JSON files containing the original colors, including any edits accepted with Done. Cancelling Preferences discards pending library changes. Exported files stay on disk.

Candy and Porcelain offer warm light surfaces; Midnight, Evergreen and Wildberry offer darker colors. Copper and Gunmetal add a fine brushed finish. Additional translucent appearances are described below.
**Frost**, **Sapphire**, **Crystal**, **Slate** and **Prism** add translucent window finishes. Frost is light glass; Sapphire is deep blue glass. The title bar finish also fills the space beneath the native window buttons. Crystal uses bright cool edges, Slate has the strongest frosted panels, and Prism has a subtle blue-violet sheen. Charts and process data keep dark, readable surfaces. On Windows 11 build 22621 or later, WinMon uses the system Acrylic or Mica backdrop when available; elsewhere these themes keep their colors with opaque surfaces. Windows high contrast always uses system colors.

To put a picture behind the window, open **Preferences → Appearance**, select **Choose…** next to **Background picture**, then set **Picture opacity** from 5% to 40%. The chart shows the picture at that opacity. Gauges and lists show it fainter so their text stays readable, and chart lines gain an outline. Heatmaps keep a plain background. WinMon stores its own scaled copy beside its settings, so you can move the original. **Remove** deletes that copy when you save. The picture replaces the glass effect of translucent themes, and Windows high contrast hides it.

Choose how the resource gauges look under **Preferences → Appearance → Gauges**: **Bowl** (the default), **Needle**, **Segmented arc**, **Left bar**, **Bottom bar**, **Segmented bar**, **History line**, **History bars**, **History backdrop** or **None**. The **Gauges** tab previews the six resource gauges in the selected style. Every style keeps the same height, so the chart doesn't move when you switch. **Bowl** and **Segmented arc** hold the reading inside a nearly round arc, with the detail line below. **Needle** draws a half-circle dial with the reading underneath; its detail line, such as clock speed or memory in use, appears when you hover the tile. Radial gauges sit below the resource name for clearer spacing. The full-view gauge row uses the window's full content width, with the same tile margins as Compact view. The three history styles chart each resource over the gauge peak window (2 minutes by default) and break the chart where sampling stopped. **History line** and **History bars** put the detail beside the reading; when it does not fit, hover the tile to see it. Each bar is the highest reading in 1/24 of the window, or 1/12 in the narrowest tiles. **History backdrop** fills the tile with the chart behind larger text, so the chart can pass behind the reading. **None** hides the gauges.

See [Light appearance and additional palettes](example/README.md#appearance-examples) in the examples.

<details>
<summary>Compare palettes and view Preferences</summary>

| Neon | Arcade | Tropical |
| --- | --- | --- |
| [![Neon palette with vivid cyan, pink, lime and violet chart colors](example/example_neon.png)](example/example_neon.png) | [![Arcade palette with saturated primary and secondary chart colors](example/example_arcade.png)](example/example_arcade.png) | [![Tropical palette with warm colors balanced by blue and teal](example/example_tropical.png)](example/example_tropical.png) |

The three custom palettes retain their supplied hues; lightness changes where a theme needs more contrast. Open an image for the full-size view.

![WinMon Appearance settings with a combined theme, Neon chart palette and resource gauge preview](example/example_settings.png)

The Preferences image above is from the installer/portable configuration. Store builds hide the GitHub update controls and use Store-managed updates. Their **Start WinMon when I sign in** uses the package's startup task, so WinMon also appears in Windows **Settings > Apps > Startup**. If you turn it off there, or a policy decides, WinMon's Preferences say so and leave the change to Windows:

![WinMon Store Appearance settings with the combined preview and no Updates section](example/example_settings_store.png)

</details>

The Preferences sidebar lists **General**, **Appearance**, **Monitored devices**, **History**, **Hardware sensors**, **Process traffic**, and **Automatic captures**. Installer and portable builds also have **Updates**. Hardware sensors and Process traffic show **On**, **Off**, or **Unavailable** beside their sidebar labels. **Save** applies settings across sections. Reopening Preferences returns to the last section you viewed during this app session, even if you closed it without saving. Appearance has **Theme & Charts**, **Gauges**, and **Custom palettes** tabs. History separates recent history from longer trends. General starts with sign-in, view at startup and system tray behavior, followed by the **Show or hide WinMon** shortcut and language. The shortcut defaults to **Ctrl+Shift+M**. Use **Reset shortcut** to restore it.

Press **Ctrl+E** to open Export CSV, **Ctrl+P** to open Preferences, or **Ctrl+Shift+I** to open Hardware Info in Full or Compact view. In Full view, **Help → Keyboard shortcuts** lists the bindings by where they work. The Global section shows the current show/hide binding, **Off** when disabled, or an unavailable status if Windows could not register it. Press **Esc** to close the reference.

After sleep or a display change, WinMon waits three seconds for monitors to reconnect before recovering its window position. It remembers the monitor chosen by dragging, resizing or Windows-key placement shortcuts during the current run. If that monitor stays disconnected, the window remains accessible on another display and returns when its monitor reconnects. Moving the window yourself chooses a new position.

**Preferences → Monitored devices → Network interface** defaults to **Automatic** and shows the current adapter. Automatic switches to another connected adapter on the first sample after WinMon detects that its current one disconnected. You can choose a specific Ethernet or Wi-Fi interface, including one that is currently disconnected. A manual choice stays selected if that interface disconnects, and its readings show as unavailable until it reconnects. Changing the choice starts fresh rate and total measurements.

Choose **Windows display language** or select English, Simplified Chinese, Russian, Spanish, Brazilian Portuguese, German, Japanese, French, Polish or Korean in Preferences. Language changes apply when you save.

**Tools → Hardware Info** opens a dedicated dialog with CPU, motherboard, RAM, graphics adapters, physical drives, local volumes and network adapters in expandable sections. Collapsed headers show a short summary on the right; expand them for the full details. Refresh the snapshot or copy the complete report, including collapsed details, for troubleshooting. Monitoring continues while Hardware Info is open.

The desktop motherboard report shows the manufacturer, model and board version.

**Help → About WinMon** opens a separate dialog. It shows the installed version, copyright, MIT license and GitHub source link. **Third-party licenses** opens a scrollable list of the optional sensor service components, with Microsoft packages in a collapsed section. Store builds show the Microsoft section only. Each license link opens the corresponding license or package terms in a browser. Installer and portable builds share the existing update checker: **Check for updates** reports the result here, and **Update now** appears when an update is available. Updating closes About and uses the main window’s existing download, cancel and restart flow. Microsoft Store builds show that updates are Store-managed and offer no GitHub update actions.

Choose **Help → WinMon Guide** in Full view or press **F1** in either view. Start with **Common tasks** to investigate a spike in History, find a busy app in Processes or save a shareable incident. **Feature reference** covers the dashboard controls and includes an illustrated chart walkthrough. Select a topic to see its steps. The topic list moves above the instructions in a narrow window.

**Open History** closes the Guide and opens the History window. Actions such as **Show Processes**, **Show chart controls** and **Show Export** point out the named control in the dashboard. Reopening the Guide during the same session restores the selected topic and its scroll position.

## Performance Tests

Open **Tools → Performance Tests…** from the Full window. Choose **CPU/GPU Stress Test**, **Memory Speed Test**, **Disk Speed Test**, or **Network Speed Test** in the sidebar. Configure the selected test and choose **Start test**.

Only one test can run at a time. You can switch pages while a run continues. The footer shows the active test and its **Stop test** button. Return to a page to view or copy its result. Close the window during a run to choose whether to stop the test and wait for cleanup. The main monitor can close while Performance Tests stays open.

The sidebar uses short CPU/GPU, Memory, Disk and Network labels, with the full test title above each section. **F5** starts or stops the current test. While a test runs, the taskbar button shows progress and Windows stays awake. A test that ends while you are on another page is marked **Finished** in the sidebar until you open it. If a test is slow to stop after **Stop and close**, closing the window again closes it at once.

Use `WinMon.exe --performance-tests` to open the window directly. The existing `--stress-test`, `--memory-speed-test`, `--disk-speed-test`, and `--network-speed-test` shortcuts open the corresponding page in the same window.

## Network Speed Test

Select **Network Speed Test** in Performance Tests.

Choose **Automatic (M-Lab)** or **Cloudflare** under **Provider**. Read the selected provider's consent text and select **Start test**. Changing providers clears the previous results and asks for consent again.

The chart overlays download and upload from their own start times, with download in Mbps on the left axis and upload in Mbps on the right. The result shows the server and the amount of test data transferred. **Stop test** cancels an active run. **Run again** starts a fresh test with the selected provider. The results reflect your connection to that provider's server, including any VPN on the route.

- **M-Lab** selects a nearby server and streams data over one secure WebSocket per direction for up to about 10 seconds. Each chart point shows the rate over a sampling interval, and the chart uses a fixed 10-second scale. If a transfer is interrupted, the result keeps available readings and identifies the interruption. **TCP latency** is the minimum round-trip time the server reported during the test. M-Lab publicly publishes test data, including your public IP address. [M-Lab privacy policy](https://www.measurementlab.net/privacy/) · [M-Lab acceptable use policy](https://www.measurementlab.net/aup/)
- **Cloudflare** times increasingly large HTTPS requests. Each chart point shows the rate for one request. The chart scales to include the last completed request in either phase. **HTTP latency** is the median round-trip time of three requests before the transfers. Cloudflare receives your IP address and test traffic. [Cloudflare speed test privacy information](https://speed.cloudflare.com/) · [Cloudflare terms of use](https://www.cloudflare.com/website-terms/)

## Stress test

Select **CPU/GPU Stress Test** in Performance Tests.

Choose **CPU + GPU**, **CPU**, or **GPU**, then select a graphics adapter if needed and choose the duration. WinMon defaults to **CPU + GPU** when it finds a compatible adapter and **CPU** otherwise. Expand **Temperature limits** to set an optional stop temperature for a device that has a live sensor reading. Select **Start test**. CPU load ramps up automatically and holds at full load. The preview next to the configuration shows how busy each logical processor is in CPU-only mode. GPU and combined runs show the rendered workload. The chart pairs utilization on the left with available temperatures on the right. In combined runs both temperatures share the same scale. Labeled lines mark configured stop limits. For brief CPU sensor misses, the chart holds the last valid temperature for up to two sensor updates and less than eight seconds before showing a gap. Temperature stops still use fresh readings. Select **Stop test** to end early. The chart and the last preview stay visible with peak readings and the reason the run ended.

The results show CPU throughput in millions of arithmetic iterations per minute and GPU throughput in billions of workload pixels per minute. Scores use completed work measured after ramp-up and normalized to one minute. Compare runs with the same workload mode and score version, shown in the results table. An interrupted run can show partial throughput if enough work was recorded to produce a sample.

GPU tests automatically run shader, geometry, and texture phases for equal portions of the time after warm-up. The preview identifies the current phase. Expand **Advanced GPU options** to run a single workload. Results and **Copy result** report each measured phase separately, including the texture working-set size. Compare scores for the same phase, working-set size, workload mode, and score version.

GPU workloads render offscreen on the selected adapter. The chart shows sampled utilization of that adapter's 3D engines.

The window uses the saved WinMon appearance and temperature unit. If the appearance is **System**, the window follows Windows light and dark mode. CPU temperature needs the optional hardware sensor service. GPU temperature depends on the selected device and driver.

## Monitoring overhead

WinMon samples once per second and keeps recording while hidden or minimized, without drawing the dashboard. CPU and memory use depend on process count, retained history and enabled features. The November 9 profile of 4.0.6 averaged 0.25% of machine CPU and 162.5 MiB working set over 150 seconds on a 12-thread desktop, with history still filling and optional per-process network monitoring off. See the [performance history](PERFORMANCE-HISTORY.md#readme-refresh-profile-november-9-2026) for the conditions and the [developer guide](DEVELOPMENT.md#performance) to measure your own system.

## Record WinMon performance

If WinMon itself is slow or misses samples, open **File → Preferences → General → Diagnostics**, check **Record performance log**, and save. Reproduce the issue, then clear the checkbox and save to stop. Recording also stops after 30 minutes, at 8 MiB, or when WinMon exits. While the box stays checked, WinMon starts a new recording each time it starts.

Choose **Open performance logs folder** to find the four most recent local recordings. The log measures sampling, dispatcher and dashboard timings, garbage collection pauses and history saves. It excludes process names, paths and endpoints.

## Updates

Installer and portable builds check GitHub for newer stable releases and offer **Update now** in the footer when a verified update is available. The footer stays at the bottom of the window however short it is, and keeps **Update now** after a cancelled or failed download so you can try again. **Update now** checks once more first, so it installs the newest release even if another was published after the offer appeared. The updater downloads the update, saves preferences, exits, and restarts at the same location. History recorded before the update is kept, so the chart and Capture mode continue after the restart; updating from 2.0.4 or earlier starts with empty history, because those versions do not save it. Preferences includes a manual check and an option to disable automatic checks. Store builds disable these controls and use Store-managed updates.

When there is no newer WinMon, the footer offers **ResourceMon**, which replaces WinMon. **Update now** opens the ResourceMon installer. After you finish it, WinMon uninstalls its separately installed CLI and MCP server, closes, and opens its own uninstaller. If you cancel the installer, WinMon stays. A portable copy removes its services and startup entry, then asks you to delete its folder. WinMon settings, history and captures stay on your PC. ResourceMon can open saved incidents, but does not import settings or history. Register your MCP clients again with ResourceMon.

In-app updates require a release signed with the update key already trusted by your copy of WinMon. Earlier copies without the updater require a manual upgrade. See [update setup and behavior](UPDATING.md) for publishing and recovery details.

## Build from source

See the [developer guide](DEVELOPMENT.md) for SDK requirements, build commands, tests and diagnostics, or the [release guide](../packaging/RELEASING.md) to create installer and portable packages.

## A few useful details

- Diagnostic logging is always on. App logs use `%PROGRAMDATA%\WinMon\Logs\App\<Windows SID>` when provisioned, with `%LOCALAPPDATA%\WinMon\Logs` as a fallback; service logs use `%PROGRAMDATA%\WinMon\Logs\Service`. Each active app set and the shared service set retain up to 10 MiB each. Open the current app folder from **Help → About WinMon → Open logs folder**. Repeated warnings and errors are summarized during operation and shutdown. Logs record errors, startup and connectivity changes without monitored process names or network endpoints, and are never uploaded automatically. Network summaries include coverage reasons and loss counts; service logs distinguish request failures and polling-rate rejections. An unreadable process discovered without observed traffic does not by itself mark traffic incomplete; actual coverage gaps remain flagged even after rates recover.

- Disk percentages show **active time**, rather than storage space used. Network throughput measures activity on the selected Ethernet/Wi-Fi adapter.
- GPU utilization reflects the busiest engine across all GPUs in Automatic mode, or within the GPU chosen under Preferences → Monitored devices. Its gauge temperature, when supplied by the driver, belongs to that same physical adapter. GPU details show available temperature thresholds, fan RPM and power readings; unsupported fields remain unavailable. A confirmed stopped fan can read 0 RPM.
- CPU details may list **System thermal zones**. These are ACPI readings, not CPU die/package temperatures, and do not appear on the CPU gauge. The CPU **Performance limited** indicator can reflect power, firmware or thermal limits; it does not identify the cause. GPU thermal indicators require a driver-reported warning threshold.
- Built-in GPU and system thermal-zone collection needs no driver installation. In signed desktop builds, go to **Preferences → Hardware sensors**, check **Enable hardware sensors** and select **Save** to set up the optional CPU sensor service. Setup requires administrator approval and installs the official PawnIO driver if needed. If Windows requests a restart, return to Preferences afterward and enable hardware sensors again. WinMon reconnects to an installed service on launch without elevation. Use **Repair CPU temperature monitoring** or **Remove CPU sensor service…** for maintenance. Removing the service leaves PawnIO and network monitoring installed. Unsigned development builds cannot provision the service, and Store builds show the optional service as unavailable.
- CPU Details shows the temperature sensor name, source and peak for that sensor. It also shows live **CPU package power** in watts and fan speeds when available. The live CPU gauge and Details can show the last valid temperature through up to two missed updates, for less than eight seconds from the last valid reading. Recorded samples keep the same reading, so charts, History and thermal captures do not break or restart on a brief sensor miss. Recorded CPU temperatures are included in saved incidents and retained with detailed history when **Keep history across restarts** is enabled.
- With **Enable hardware sensors** on, CPU Details can show motherboard temperatures and voltages. It skips system fans reporting 0 RPM. GPU Details can show hotspot and video memory temperatures, watts, and individual fan speeds. Disk Details shows endurance used and available spare for supported NVMe drives. These additional readings appear when the device provides them.
- Use **Preferences → Hardware sensors → Expanded metrics** to select the RPM source for the CPU and GPU fan rows. GPU can use a detected motherboard fan or pump, even if CPU already uses it. WinMon remembers the GPU choice per adapter. **Automatic** uses the default CPU or GPU fan reading. A selected channel that goes offline shows a dash until readings resume. If you use an older sensor service and only see **Automatic**, use **Repair** to install the current service.
- Unavailable readings appear as a dash and leave gaps in the chart. Very short-lived processes can exit between samples; process totals may not account for all system activity.

- Resource collection continues when optional service or connection enumeration stalls. Those details may briefly be unavailable under load; late observations are discarded rather than attached to newer readings. Repeated sampling restarts do not accumulate blocked queries. Sleep and other unmeasured intervals appear as gaps.
- The optional hardware sensor service reports CPU readings first. If a motherboard or GPU sensor times out and the service can recover safely, CPU monitoring resumes while that category stays unavailable until the service restarts.
- WinMon attempts to finish pending automatic incidents with the samples collected so far when Windows signs out.
- The empty network probe target field shows `8.8.8.8` as an example; enter a target to enable probing.
- Systems with multiple active processor groups are currently unsupported.
- To end a process, right-click a live **Individual** row and confirm **End process**. In **Grouped** mode, confirm the list to end all current processes in that group, including idle members. Processes started after confirmation opens are not included. Unsaved work can be lost; historical, system and WinMon rows cannot be terminated through this action.
- To end a process and everything it started, right-click it in **Individual** or **Tree**, or open **More**, and choose **End process tree**. WinMon lists every affected process and asks first. It then checks each process again before ending it. If the tree contains WinMon, a process Windows depends on, or one WinMon does not have access to, nothing is ended.
