# WinMon

> [!IMPORTANT]
> **WinMon is moving to [ResourceMon](https://github.com/galenblakeman/ResourceMon)**, a small, fast system monitor for Windows, macOS and Linux that replaces it. **[Download ResourceMon](https://github.com/galenblakeman/ResourceMon/releases/latest)**
>
> The next WinMon release will offer the move in its update footer and can uninstall WinMon afterwards. ResourceMon opens your saved WinMon incidents, but does not import settings or history.

**Find out what’s slowing down your Windows PC, even after the slowdown is over.**

Task Manager shows you what’s happening *now*. WinMon also shows you what *happened*: the spike ten minutes ago, the stutter during last night’s game, the fan that kicked in while you were away. Rewind to any moment and see which apps were responsible. Or just ask.

[**Download WinMon 7.1.0**](https://github.com/galenblakeman/WinMon/releases/tag/v7.1.0) · [See it in action](docs/example/README.md) · [User guide](docs/USER-GUIDE.md)

**Free and open source · Windows 10 and 11 (x64) · Signed installer or portable ZIP · Nothing else to install**

![WinMon dashboard showing live resource gauges, an activity spike and ranked processes](docs/example/example_individual.png)

## Why WinMon?

### Catch the culprit after the spike passes
Your PC froze for a few seconds, then recovered. Open **History**, click the spike and see what was busy before, during and after it. WinMon also shows Windows events from the same moment. Save it as an incident to look at later or share with someone who can help.

![WinMon History comparing process activity around a CPU spike](docs/example/example_history.png)

### Let WinMon watch for you
Set a rule such as “CPU above 90% for 30 seconds” and WinMon records the next slowdown on its own. It can also record the moment an app stops responding, or just alert you. With optional background collection, it keeps a seven-day record of resources, temperatures and fans even while it’s closed, plus hourly network traffic per app that only you and administrators can see, listed in Connections. The machine-wide collector records the Windows volume and the first other fixed drive, which can differ from the two drives selected in the desktop app. You can spot problems that only happen overnight or at startup. [Record the next spike](docs/example/README.md#record-the-next-spike) · [Review activity while WinMon was closed](docs/example/README.md#review-activity-while-winmon-was-closed)

### Just ask
Type a question and get an answer based on your PC’s own readings:

- *“Why is my PC slow?”*
- *“Which apps used the most CPU in the last 12 hours?”*
- *“Did my PC shut down unexpectedly this week?”*
- *“CPU temperature over the last week”*
- *“What process is using port 8080?”*
- *“What is using my VRAM?”*
- *“Record the next 60 seconds”*

Ask AI can chart your history, correlate CPU, memory, GPU, disk and process identity at one exact retained sample, compare current activity for both monitored disks, identify the selected desktop row, find and compare saved incidents, and take you straight to the right spot in History or Processes. Use a free local model (Ollama, LM Studio, Jan, Unsloth Desktop or llama.cpp) or connect OpenAI or Claude. [Try Ask AI](docs/example/README.md#chart-recorded-readings-with-ask-ai) · [Set up Ask AI](docs/APP.md#ask-ai)

### See everything in one place
CPU, memory, disk, network and GPU on one shared timeline, with temperatures where your hardware supports them. Stack the five busiest apps over time to see what caused a spike. Rank apps by what they’re using, including GPU memory, see which ones are on the network, save a week of trends to CSV, get a notification when a drive runs low, an app exits or a service stops, look back over 30 days of crashes, unexpected shutdowns and disk errors, follow Windows services and how each one starts, and check what launches at sign-in, including scheduled tasks and packaged apps.

Usage totals what each app used this session, over the last 12 or 24 hours, on a chosen day, or over 7 or 30 days. **Tools → Memory growth** lists running processes whose memory has kept climbing for hours or days.

Double click a row in Processes, Services, Startup Apps, Usage, or Connections to open its properties. A process's properties name its parent, or say that the parent is no longer running. Switch Processes to **Tree** to see what started what, or end a process together with everything it started.

Live readings keep updating while WinMon loads friendly app names and version details. The network gauge starts a new byte total when Windows resets its adapter counters.

| Small multiples | Focus: Network |
| --- | --- |
| [![Aligned resource charts](docs/example/example_small_multiples.png)](docs/example/example_small_multiples.png) | [![Network receive and send history](docs/example/example_focus_network.png)](docs/example/example_focus_network.png) |

### Keep an eye on one app
Pop out a small always-on-top monitor for a single app or service from its row or Properties dialog while you game, build or render. Connections and Startup Apps offer it when the row identifies a monitorable executable. [Try Pop-out Monitor](docs/example/README.md#watch-one-app-in-a-pop-out-monitor)

### Make it yours
Switch to a compact always-on-top view, or pick from more than a dozen themes, including translucent glass finishes, and chart palettes you can create and share. Choose gauges that chart recent history, or put your own picture behind the window at the opacity you like. [Explore layouts and themes](docs/example/README.md#appearance-examples)

![WinMon Compact view with live gauges](docs/example/example_compact.png)

### Test your hardware
Stress-test your CPU and GPU, and benchmark memory, disk and internet speed from **Tools → Performance Tests**. [See the tests](docs/example/README.md#check-cpu-and-gpu-performance-under-load)

## Private by design

- **No analytics, no ads, no automatic diagnostic uploads.** Your readings stay on your PC.
- **AI on your terms.** Ask AI is off until you turn it on. With a local model, your readings stay on your PC. With a cloud provider, you can review readings before sending; Auto-approve still asks before sending follow-up readings selected after the model has seen WinMon data.
- **Signed and open source.** Releases and in-app updates are signed. You can read every line of the code.

[Privacy policy](docs/PRIVACY.md)

## New in 7.1.0

- **See what fills your graphics card:** sort Processes by **GPU mem**, stack GPU memory in the **Top processes** chart, or ask “What is using my VRAM?” The CLI, MCP and process CSV include it too.
- **Find memory that keeps climbing:** **Tools → Memory growth** lists running processes whose memory has risen steadily for hours or days, even across WinMon restarts.
- **See where an app’s traffic went:** right-click an app in Connections and choose **Copy traffic history** for its totals, a timeline and its busiest remote IP addresses.
- **Spot short spikes on long charts:** each point now shows the highest reading it covers, so a brief spike stays visible.
- **Watch recent history in the gauges:** three new gauge styles chart the last few minutes inside each tile.
- **Add your own picture:** put it behind the window at the opacity you like.

[Try the new features](docs/example/README.md) · [What each feature does](docs/USER-GUIDE.md#in-version-710)

## For power users and developers

- **WinMon CLI:** a live terminal dashboard, JSON reports and unattended incident capture with automatic rotation. **Ctrl+C** cancels the dashboard and discards queued keys. Capture can keep running while an open bundle delays cleanup, and a failed collector ends capture with an error. [CLI guide](docs/CLI.md)
- **WinMon MCP:** ask Codex or Claude Code “Why is my PC slow?” and let it dig through your saved history. Live MCP sampling follows the installed desktop app's selected drives when the server starts; restart the client session after changing them. Sensitive reads and incident recording require approval in a local Windows dialog for each call. [MCP setup](docs/MCP.md)

![WinMon CLI showing live resource panels and a ranked Processes table](docs/example/example_cli_processes.png)

Both have their own installer and portable ZIP. [Download packages](https://github.com/galenblakeman/WinMon/releases/latest) · [Migrate from older bundled releases](docs/INSTALLER-MIGRATION.md)

---

[WinMon App guide](docs/APP.md) · [Platform requirements](docs/APP.md#platform-requirements) · [Build from source](docs/DEVELOPMENT.md#build-and-test) · [Report an issue](https://github.com/galenblakeman/WinMon/issues) · [MIT License](LICENSE)

Third-party licenses are listed under **Help → About WinMon**.
