# WinMon examples

[Download WinMon](https://github.com/galenblakeman/WinMon/releases/latest) · [Overview](../../README.md) · [WinMon App guide](../APP.md)

- [Take the guided tour](#take-the-guided-tour)
- [Find what was busy during a CPU spike](#investigate)
- [See which apps made up a spike](#see-which-apps-made-up-a-spike)
- [Explain a recorded spike with Ask AI](#explain-a-recorded-spike-with-ask-ai)
- [Chart recorded readings with Ask AI](#chart-recorded-readings-with-ask-ai)
- [Record and compare incidents with Ask AI](#record-and-compare-incidents-with-ask-ai)
- [Ask about an app’s usage on a specific day](#ask-about-an-apps-usage-on-a-specific-day)
- [Review activity while WinMon was closed](#review-activity-while-winmon-was-closed)
- [Record the next spike while you're away](#record-the-next-spike)
- [Record an app that freezes](#record-an-app-that-freezes)
- [Get an alert when something stops or fills up](#get-an-alert-when-something-stops-or-fills-up)
- [Check for crashes and disk errors](#check-for-crashes-and-disk-errors)
- [Find which app is sending data](#find-which-app-is-sending-data)
- [See where an app’s traffic went](#see-where-an-apps-traffic-went)
- [Compare RAM use with committed memory](#compare-ram-use-with-committed-memory)
- [See what is using GPU memory](#see-what-is-using-gpu-memory)
- [Find memory that keeps climbing](#find-memory-that-keeps-climbing)
- [See whether a service's workers are busy](#see-whether-a-services-workers-are-busy)
- [See what used CPU after an app closed](#see-what-used-cpu-after-an-app-closed)
- [See what started a process](#see-what-started-a-process)
- [Keep an app in view as rankings change](#keep-an-app-in-view-as-rankings-change)
- [Watch one app in a Pop-out Monitor](#watch-one-app-in-a-pop-out-monitor)
- [Keep live readings visible in less space](#keep-live-readings-visible-in-less-space)
- [Chart recent history in the gauges](#chart-recent-history-in-the-gauges)
- [Show a cooling pump or fan under a meter](#show-a-cooling-pump-or-fan-under-a-meter)
- [Check CPU and GPU performance under load](#check-cpu-and-gpu-performance-under-load)
- [Compare memory and disk speed](#compare-memory-and-disk-speed)
- [Measure your internet connection](#measure-your-internet-connection)
- [Record a slowdown from the command line](#record-a-slowdown-from-the-command-line)
- [Investigate an incident with a coding agent](#investigate-an-incident-with-a-coding-agent)
- [Put a picture behind the window](#put-a-picture-behind-the-window)
- [Appearance examples](#appearance-examples)

## Take the guided tour

1. In Full view, choose **Help → Guided tour → Start with the basics**. The tour highlights the CPU gauge, chart range and process ranking, then shows how to find a recent peak.
2. Choose **Pause tour** to try a highlighted control at your own pace, or choose **Read aloud** for narration through the Windows voice. **Resume tour** picks up from the current step.
3. Finish the tour and choose whether to keep the view settings you tried. To practice one task, choose a topic such as **Charts** or **Automatic captures** from the same Help menu. [Tour controls](../APP.md#get-started)

## Investigate

### What was busy during that CPU spike?

1. In Full view, choose **History** above the chart or press **F7**. It opens at the CPU peak in the retained recording. Click another point on the timeline if the slowdown happened earlier.
2. Open **Compare periods**. In this recording, the first Chrome process averages 22.9% CPU before the spike, 52.1% during it, and 26.2% afterward. That's the largest change in the table and gives you a process to investigate.
3. To keep that part of the recording, choose **Save incident…** and select a time span.

[![History at the CPU peak, with Chrome rising from 22.9% before the spike to 52.1% during it and falling to 26.2% afterward](example_history.png)](example_history.png)

Expand **Events** to see Windows events near the selected moment. Use **Crashes** to look for recurring failures on the timeline.

If the spike is still on the main chart, [click it to inspect that moment](example_snapshot.png). Use **Pause view** in the chart footer to hold the latest observation, then choose **Resume live** to catch up. The gauges stay live. For an older spike, try **History → Longer trends**. Select the minute peak and use **Open detailed history** if it is still retained, or **Find saved incident** to look for an automatic recording that covers it. [History and retention details](../APP.md#catch-the-spikeeven-after-it-passes).

## See which apps made up a spike

1. In **Processes**, set **Sort by** to the resource you want to break down, such as **CPU**, **Memory** or **GPU memory**.
2. Choose **Top processes** in the **Chart** menu. The chart stacks the five busiest apps, combining processes that share an executable, and puts the rest in **Other processes**.
3. Hover over the spike to read each app's value, or click it to inspect that interval. [Chart options](../APP.md#your-system-at-a-glance)

## Explain a recorded spike with Ask AI

1. [Set up Ask AI](../APP.md#ask-ai). For a local provider, turn WinMon data **On**. For a cloud provider, choose **Review every time** to see which readings would be sent.
2. Open **History** and select a reading near the spike, or open a saved incident and pick its trigger. Choose **Explain spike**.
3. If prompted, review the readings and choose **Send data**. Compare the answer with **WinMon data used**. In a saved incident, the snapshot can include the before, during and after comparison, nearby Windows events and an overlapping disk trace if those were recorded. [How Ask AI uses readings](../APP.md#use-the-ask-ai-panel)

## Chart recorded readings with Ask AI

1. With WinMon data enabled in Ask AI, send **“Plot CPU usage over the last hour.”** In cloud Review mode, inspect the coverage in the preview and select **Send data**.
2. Open **View data** to inspect the plotted readings. The chart shows peaks for the displayed intervals and leaves gaps where readings are missing.
3. Try **“Plot GPU temperature over the last seven days”** for a longer view. When a reply offers **Show … in History**, select it to inspect the peak or its recorded minute. Saved charts stay with the reply in Ask AI History. [Chart and data controls](../APP.md#use-the-ask-ai-panel)

## Record and compare incidents with Ask AI

1. In Ask AI, send **“Record the next 60 seconds.”** Select **Start recording** and reproduce the slowdown while the timer runs. WinMon saves an incident locally when the timer finishes.
2. Select **Analyze incident** in the recording reply. Use **WinMon data used** to inspect the readings around the saved selection.
3. Try **“Find saved incidents today.”** Use two IDs from the results in **“Compare incident #A1B2C3D4 and #E5F67890 using CPU utilization.”** Replace the example IDs and choose a metric available in both recordings. Check recorded coverage before comparing their peaks. [Incident search and comparison](../APP.md#use-the-ask-ai-panel)

## Ask about an app’s usage on a specific day

1. Open **Usage**, set **Period** to **Day**, and pick a date from the calendar. Select a row to see its recorded CPU time, even if the app has exited.
2. With Ask AI enabled, right-click the row and choose **Ask AI**. The question includes the app and selected date. Edit it if needed, then send it.
3. Check the recorded coverage in the reply. For an app outside the ranking, type a question such as “How much CPU did `chrome.exe` use yesterday?” [Usage over longer periods](../APP.md#usage-over-longer-periods)

## Review activity while WinMon was closed

1. In the signed desktop installation, open **Preferences → Background collection**, enable **Collect resource trends when WinMon is closed**, and save. Approve administrator setup when prompted.
2. Close WinMon and leave the computer awake while the activity you want to observe runs. Reopen WinMon afterward.
3. Open **History → Longer trends**, choose **This computer** as the history source, and select a recorded minute to inspect resource readings and coverage. Recent charts also recover missing service readings from up to the last hour, bounded by your history retention.
4. If the network service is installed, open **Connections** and choose **Last 12 hours**, **Last 24 hours** or **Last 7 days** under **Background** in the traffic-period list to rank apps by the data they received and sent. You can also ask Ask AI **“Which apps used the most network while WinMon was closed?”** Both show when part of the period was not recorded.

Resource trends show when the computer was busy but not which app was responsible; only network traffic is recorded per app. To identify an app behind a CPU, memory or disk spike, keep the desktop running and [record an automatic incident](#record-the-next-spike). [Setup, clearing and limits](../APP.md#background-collection).

## Record the next spike

Set WinMon to save the evidence when Chrome gets busy while you're away.

1. Open **File → Preferences → Automatic captures** and select **Turn on automatic captures and alerts**.
2. Under **Apps & services**, choose **Add rule**. Set **Target type** to **Executable** and **Metric** to **CPU**, enter `chrome.exe`, and set a threshold and duration. Choose **Add to list**, then **Save**. The rule measures CPU as a percentage of one logical processor and combines matching processes.
3. After the rule fires, choose **History → Open incident…** and open the matching `.wmincident` file. History opens at the trigger so you can review the readings around it, even after it has rolled out of recent history.

WinMon saves a text report alongside the incident. [Automatic capture settings and saved reports](../APP.md#automatic-captures).

To catch sustained heat instead, configure a temperature rule under **Built-in triggers**. It uses a Celsius threshold and requires a reading from the chosen sensor. [Temperature trends and captures](../design/TEMPERATURE-HISTORY.md).

## Record an app that freezes

1. Open **File → Preferences → Automatic captures** and select **Turn on automatic captures and alerts**.
2. At the end of **Built-in triggers**, enable **App not responding**, keep the default 3 seconds or set your own duration, and choose **Save**. Windows takes about five seconds to mark a window as not responding, so the default captures about 8 seconds into a freeze.
3. After a freeze, choose **History → Open incident…** and open the matching `.wmincident` file to see what was busy around it. The report names the app. WinMon 6.4.8 and earlier cannot open these incidents. [Capture rules](../APP.md#set-capture-rules)

## Get an alert when something stops or fills up

1. In **Preferences → Automatic captures**, select **Turn on automatic captures and alerts** and find **Alerts**.
2. For low disk space, enable a drive and set the free space in GiB. For an app exiting or a service stopping, choose the type, enter the executable or Windows service name, set how long it must stay stopped, and select **Add alert**.
3. Choose **Save** and leave WinMon running. It must see the app or service running before it can report that it stopped. Missed a notification? **Auto Captures** in the chart toolbar lists the last ten alerts since WinMon started.

To be notified by a capture rule without saving a report, select **Alert only** beside it. [Alert details](../APP.md#get-an-alert-without-a-capture)

## Check for crashes and disk errors

1. Open **History → Reliability** and choose **Last 7 days** or **Last 30 days**.
2. Look for repeated app crashes or hangs, unexpected shutdowns, and disk or file system errors. An unexpected shutdown shows the time Windows next started.
3. Read the line above the list before you treat an empty list as good news. It says when a Windows log doesn't cover the whole period. [Reliability details](../APP.md#check-reliability)

## Find which app is sending data

1. Open **Connections**. If you see **Enable monitoring**, select it to open **Preferences → Process traffic**. Enable **Monitor network traffic by process** and choose **Save**. With monitoring running, choose **Send/s** to rank apps by recent upload rate.
2. Compare **Send/s** with **Sent** for the selected traffic period. In the example, WinMon's illustrative row shows 107.5 KB/s and about 18.7 MB sent over the last five minutes.
3. Select an app and choose **Properties** to see its TCP connections and UDP endpoints. You can inspect endpoints with the monitoring service off. If you only need endpoint lists, dismiss the banner with its close button. You can enable traffic monitoring later in **Preferences → Process traffic**.

[![Connections showing WinMon's send rate, five-minute sent total, and the Properties button](example_connections.png)](example_connections.png)

Choose [Focus: Network](example_focus_network.png) from the **Chart** menu to compare the selected adapter's download and upload over time. The per-app numbers in Connections cover all adapters. [Connection and traffic measurements](../APP.md#see-which-apps-have-network-connections).

From a terminal, use `WinMon.Cli traffic --duration 20 --sort sent --top 10 --format json` to rank apps by observed bytes sent during a new collection. The report includes the monitoring service state and traffic coverage.

To revisit an earlier upload spike, open **History → Longer trends**, choose **Network**, and click the send peak on the chart. **Open detailed history** jumps to that reading while it is retained. **Find saved incident** looks for an automatic capture that includes the same reading.

To investigate traffic from LocalSystem or another service account, run WinMon as administrator with per-process monitoring enabled. If an older service limits collection to your Windows account, update it with **Preferences → Process traffic → Repair**.

## See where an app’s traffic went

1. Open **Connections** with **Monitor network traffic by process** on, and choose a traffic period.
2. Right-click the app and choose **Copy traffic history**, then paste it into a text editor. It lists the app's totals, a timeline of average rates and its busiest remote IP addresses.
3. Read the address totals as minimums, because traffic before WinMon first saw a connection is not counted. The copy contains remote IP addresses, so review it before sharing. [Connection and traffic measurements](../APP.md#see-which-apps-have-network-connections)

## Compare RAM use with committed memory

1. Choose **Focus: Memory** in the **Chart** menu.
2. Follow the filled trace for physical RAM in use and the dashed trace for committed memory. Use the smaller resource lanes below to see whether CPU or disk activity changed at the same time.
3. Click an interval to inspect its process readings. Sort **Processes** by **Memory** to see which apps used the most RAM at that point.

## See what is using GPU memory

1. In **Processes**, click the **GPU mem** heading, or set **Sort by** to **GPU memory**. The list ranks processes by the memory they hold on the GPU shown in the GPU tile. Choose **Grouped** to combine processes from the same app.
2. Choose **Top processes** in the **Chart** menu to see how the five largest users changed over time.
3. To ask instead, enable WinMon data in Ask AI and send **“What is using my VRAM?”** Values can differ from Task Manager, which can count shared memory more than once. [How GPU memory is measured](../APP.md#find-the-process-you-need)

## Find memory that keeps climbing

1. Leave WinMon running while you work. A process needs about 14 recorded hours before it can be listed. The readings carry over when WinMon restarts.
2. Open **Tools → Memory growth**. Each line shows a process's typical memory near the start and end of the period, how much it rose and over how many hours. The live **Usage** tab also shows how many processes are listed.
3. Restart the app to free the memory, then check again after another day of use. A cache that is still filling looks the same as a leak, so one listing is not proof of a fault. [What counts as growth](../APP.md#find-slow-memory-growth)

## See whether a service's workers are busy

1. Open **Services**, find the service, and expand its row to see the host process and observed workers.
2. Turn **Workers** on and compare the parent total with the child rows. Here, Build Agent shows 4.5% CPU in total. Its host accounts for 1.0%, and its two workers account for the other 3.5%. Turn **Workers** off to measure the host by itself.

[![Build Agent expanded with Workers enabled, showing the 4.5% CPU total and the three process readings](example_services.png)](example_services.png)

Services sharing a host appear under a combined host total. [How WinMon identifies workers and reports shared hosts](../APP.md#follow-windows-services-and-their-workers).

## See what used CPU after an app closed

1. Open **Usage**, set **Period** to **Session**, and sort by **CPU time**. In the example, Example Setup used 3 minutes and 31 seconds of CPU time and has zero processes still running.
2. Check **Not attributed** for busy CPU time that WinMon couldn't assign to an app. Choose **Copy** to keep a plain-text summary.

[![Session Usage ranked by CPU time with Example Setup at 0:03:31 and zero running processes](example_usage.png)](example_usage.png)

Use **Last 12 hours** or **Last 24 hours** for recent activity across launches, or **Day**, **7 days** or **30 days** for calendar dates. Pick an ending date in the archive's time zone to compare the same days even if Windows has changed time zones. [Usage over longer periods](../APP.md#usage-over-longer-periods).

## See what started a process

1. In **Processes**, choose **Tree**. Each process appears under the one that started it, with the busiest branches first.
2. Search for a process to keep its parents in view, or open its **Properties** and read **Parent process**. A process whose parent has exited is listed at the top level.
3. To close a process and everything it started, right-click it and choose **End process tree**. WinMon lists the affected processes and asks first. Unsaved work in them may be lost. [Tree behavior](../APP.md#find-the-process-you-need)

## Keep an app in view as rankings change

1. In **Processes**, choose **Grouped** and search for Chrome. The example brings two Chrome processes into a single row so you can see their combined CPU use.
2. Click the pin beside the group and clear the search. The group stays above the rankings without using a Top slot.
3. Turn on **Pinned only** to see just your watch list. Grouped pins follow the executable when it launches again.

[![Grouped Processes showing two Chrome processes in one row](example_grouped.png)](example_grouped.png)

When you need a specific PID, switch to **Individual**. See [search with App only enabled](example_apps_only.png), [pins above the live rankings](example_pinned.png), or [Pinned only in Individual mode](example_pinned_only.png). [Search, filters, and pin behavior](../APP.md#find-the-process-you-need).

## Watch one app in a Pop-out Monitor

1. In **Processes**, choose **Grouped** and select the executable you want to follow. Choose **More → Pop-out Monitor**, or right-click the row and choose **Pop-out Monitor**.
2. Select **10m** and **Always on top**, then return to the app you’re measuring. CPU and GPU use their own scales. In Process I/O, the solid line shows reads and the dashed line shows writes.
3. Choose **Pause view** to hold the chart and its peaks while the current readings continue to update. Reopen the same target from WinMon to bring its monitor forward. [Pop-out Monitor controls and measurements](../APP.md#watch-one-target-in-pop-out-monitor)

## Keep live readings visible in less space

1. Choose **View → Compact view** to keep live gauges and peak marks visible in a short window.
2. To check a detail such as disk latency, drag the divider below the meters down. You can also focus the divider and press **Down** to expand the details or **Up** to collapse them.
3. Choose **Full** to bring back the chart and activity tabs.

[![Compact window with live readings, peak marks, the detail divider, and a Full button](example_compact.png)](example_compact.png)

In Full view, use the [live dashboard](example_individual.png) to compare the current readings with recent history. Choose [Small multiples](example_small_multiples.png) to give each resource its own scale on a shared timeline. [Chart options](../APP.md#your-system-at-a-glance).

## Chart recent history in the gauges

1. Open **Preferences → Appearance → Gauges** and choose **History line**, **History bars** or **History backdrop**. The preview shows all six gauges in the selected style.
2. Set **Gauge peak marker** to 1, 2, 5 or 10 minutes. The history styles chart the same period.
3. Choose **Save**. The styles work in Full and Compact views. [Gauge styles](../APP.md#make-it-yours)

## Show a cooling pump or fan under a meter

1. In Full view, choose **Focus: CPU**. If **Enable sensors** appears, use it to open **Preferences → Hardware sensors**, enable hardware sensors, and choose **Save**. WinMon requests administrator approval if it needs to install the service. If you want to skip setup, dismiss the banner with its close button and return to **Preferences → Hardware sensors** later.
2. Under **Hardware sensors → Expanded metrics**, select an available pump or fan for the CPU or GPU meter and save. For a shared liquid cooling loop, you can show the same motherboard pump under both meters. WinMon remembers the GPU selection per adapter.
3. Drag the divider below the meters down to see RPM in Full or Compact. The row shows a dash if the selected channel goes offline.

## Check CPU and GPU performance under load

1. Open **Tools → Performance Tests…** and choose **CPU/GPU Stress Test**. Leave **CPU + GPU** selected to load both resources, or pick a single workload to measure it on its own. For a GPU workload, select the adapter by model name.
2. Set the duration and enter any temperature limits you want to use. A limit requires a live temperature reading. Choose **Start test** and watch utilization and available temperatures as the load ramps up. CPU-only mode shows a logical-processor grid, and GPU workloads show a live preview.
3. Review peak utilization, peak temperature where available, and throughput. To compare two runs, use the same workload, adapter, duration, and throughput version.

With a temperature limit enabled, WinMon stops the workload if it reaches the limit or loses a fresh sensor reading. The cutoff also works while the window is busy.

## Compare memory and disk speed

1. Open **Tools → Performance Tests…**, choose **Memory Speed Test**, and select **Start test**. Compare sequential read, write and copy throughput, then check random-access latency.
2. Open **Tools → Performance Tests…** and choose **Disk Speed Test**. Select a drive, file size and number of passes. Use **All passes** to compare the read and write traces or choose a single pass for more detail.
3. If you stop a disk run, you can still copy the results from the passes that finished.

## Measure your internet connection

1. Open **Tools → Performance Tests…**, select **Network Speed Test**, and choose **Automatic (M-Lab)** or **Cloudflare**. Read the selected provider’s consent text, then accept it and choose **Start test**.
2. Watch the download and upload on their own Mbps axes. M-Lab uses a fixed ten-second chart. Cloudflare plots one point per HTTPS request and extends the chart when a request takes longer.
3. Compare the final download and upload rates and the transferred data total. M-Lab reports TCP latency, while Cloudflare reports HTTP latency.

If the M-Lab connection drops, WinMon labels the result **Test interrupted** and keeps the readings it collected. Here the download finished and the upload reading is unavailable.

[![Interrupted M-Lab test showing a 482 Mbps download, an unavailable upload, and the copied-result action](example_network_interrupted.png)](example_network_interrupted.png)

## Record a slowdown from the command line

Run these commands in a writable folder with the CLI installed. The first command records 30 seconds to a new file. The second finds the CPU peak and reports which processes were busy around it.

```powershell
WinMon.Cli incident record slowdown.wmincident --duration 30
WinMon.Cli incident inspect slowdown.wmincident --metric Cpu --peak
```

Open the same file in the desktop app through **History → Open incident…**. To wait for a sustained spike and retain readings around the trigger, add a threshold to the recording command. [CLI investigation examples](../CLI.md#investigate-and-export-from-the-cli).

## Investigate an incident with a coding agent

With WinMon MCP registered, ask the agent to use `read_incident_bundle` with the saved incident's absolute path and summarize the process readings around the selected time. Approve the Windows dialog that names the tool; WinMon asks for each call. To put the incident in context, ask it to use `get_resource_trends` for the matching resource and time window. Longer trends come from the desktop's saved archive. [MCP setup and tool reference](../MCP.md#available-tools).

## Put a picture behind the window

1. Open **Preferences → Appearance** and select **Choose…** next to **Background picture**.
2. Set **Picture opacity** from 5% to 40%, then choose **Save**. The chart shows the picture at that opacity. Gauges and lists show it fainter so their text stays readable.
3. To go back, select **Remove** and save. WinMon deletes its own copy and leaves your original file alone. [Customize WinMon](../APP.md#make-it-yours)

## About these examples

Click any preview to open the full-size image. The windows show illustrative identities and measurements. The process dashboard, History, chart and Compact views share one recording. Services, Usage and Connections use separate fixtures. Connections uses synthetic traffic. The captures include the Windows-composed caption buttons and use installed app icons where available.

The dashboard, appearance, Usage and Connections examples were captured December 24, 2026, with **WinMon 7.1.0** on Windows build **26300**, x64. The Services example was captured December 22, 2026, with **WinMon 7.0.0**. The Store Preferences image comes from an unpackaged build with `StoreBuild=true`. The interrupted M-Lab example uses simulated traffic in the desktop network smoke and was not recaptured for 7.1.0.

[Regenerate and verify the examples](REGENERATING.md).

<a name="customize"></a>

## Appearance examples

<details>
<summary>Show themes, palettes, and window variants</summary>

Open **Preferences → Appearance → Theme and charts** to pick a theme and customize the chart palette. Turn on **Preview CPU Focus** to check the temperature trace against the CPU series. Switch to **Gauges** to preview a gauge style, then save. [Customize WinMon](../APP.md#make-it-yours).

[![Appearance settings previewing the Dark theme and Neon chart palette](example_settings.png)](example_settings.png)

**Themes and palettes**

[![Light appearance with the Classic palette](example_light.png)](example_light.png)

[![Neon palette in Dark appearance](example_neon.png)](example_neon.png)

[![Arcade palette in Dark appearance](example_arcade.png)](example_arcade.png)

[![Tropical palette in Dark appearance](example_tropical.png)](example_tropical.png)

**Window variants**

[![Compact in Light appearance](example_compact_light.png)](example_compact_light.png)

[![Full view at its minimum width](example_narrow.png)](example_narrow.png)

The Store manages updates for Store builds, so their Preferences omit the GitHub Updates section.

[![Appearance settings in a Store build](example_settings_store.png)](example_settings_store.png)

</details>
