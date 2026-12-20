# Charts in Ask AI replies

**Status** · CPU and GPU utilization, paging reads, memory commit, CPU and GPU temperatures, disk latency, app usage, and app crashes implemented

Ask AI can include a chart when a user asks to plot data or when a chart helps explain a trend, compare values, or rank apps. The same reply format works with Ollama, LM Studio, Jan, Unsloth Desktop, llama.cpp, OpenAI, and Claude.

## What the user sees

> **You** · Show CPU usage over the last hour. What stands out?
>
> **Ask AI** · CPU usage peaked at 91% at 2:32 PM, then dropped back below 30%.
>
> **CPU usage · Last hour**  
> Line chart with a 0–100% axis and local timestamps  
> Desktop history · 2:00–3:00 PM · 54 of 60 minutes recorded  
> **View data**

The chart sits below the reply text and above **WinMon data used**. It fits the dock at its minimum width. **View data** opens a keyboard-accessible table containing the plotted timestamps or categories, values, and units. History charts use lines, and app usage charts use horizontal bars. A missing minute breaks the line, and a recorded zero remains on the CPU utilization baseline.

## How a reply gets a chart

1. The existing Ask AI skill builds a bounded chart dataset from the same typed observations it uses for its text snapshot. Give each available chart a short turn-scoped identifier and a description. Keep values, units, aggregation, source, requested range, and observed coverage in the app's typed dataset.
2. When sending a snapshot to a model, add the offered chart identifiers and descriptions to the request guidance after the existing data-sharing check. The review preview shows the exact snapshot sent to the provider. The guide contains display instructions and chart titles. Plot points stay local.
3. The model can place an optional standalone marker such as `[[chart:cpu-history]]` in the reply to select an offered chart. Resolve the marker against the current turn's chart catalog after the response completes. Suppress marker lines in streaming text, including partial markers split across chunks. Accept at most two distinct offered charts. Ignore invalid or duplicate markers and preserve the prose. If the user explicitly asked for a chart and the selected skill produced one unambiguous result, attach it even if the model omitted the marker. Use the same fallback for a direct WinMon answer. Explain when the requested data has no chartable readings.
4. Attach validated charts to `AiMessage` as local presentation metadata and persist their bounded data through `AiSavedMessage`. Older chats load with an empty chart list. Reopening a chat restores the original chart and coverage from the saved reply. Provider serialization continues to use the existing text and snapshot path. The chart control receives only typed chart data, with axes and labels driven by WinMon.

## Chart data and display

- Store the metric and unit, the source, the requested window and recorded coverage, and the displayed values. A time series also records the bucket duration, aggregation, and observed segments so the renderer can preserve gaps. Show coverage using the actual recording window and the source's observed duration.
- Start with at most 120 time buckets or 10 categories per chart. Calculate peak callouts from the original evidence. Label the displayed aggregation, such as **minute peak**, so a plotted bucket and the underlying reading can be interpreted correctly. Use a single unit per chart.
- Use a native WPF control in the existing transcript template. Follow WinMon theme colors, expose the chart title and summary to UI Automation, and localize UI labels and units. Render only completed, validated attachments.
- Use app-owned chart templates with a fixed set of chart types. For general chat, a follow-on can let the model request a chart of numbers explicitly supplied by the user, with values validated against those numbers and the chart labeled **Data you provided**.

## Acceptance

- Use scripted replies across the seven providers. Cover chart selection, missing markers on explicit requests, malformed and duplicate markers, streaming chunk boundaries, cancellation, and replies with no chartable data.
- Verify that review and denial follow the existing snapshot policy, that line charts preserve gaps and zeroes, and that rankings and coverage match the underlying observations. Reopen a saved chart and load a chat created before charts were added.
- Extend the existing Ask AI smoke to show a line chart and a ranking in dark and light themes at minimum and wider dock widths. Inspect the PNGs and exercise keyboard access to **View data**. Run the repository verification before shipping.

## What landed

Resource timelines use up to 120 points and cover up to seven rolling days. They use the snapshot's retained peaks and break at missing observations or a recorded sensor, drive, or adapter change. Paging uses reads per second. Commit is a percentage of the sampled limit, and its scale accommodates recorded values above 100%. An explicit request can attach up to three different resource timelines from available data even if the model omits chart markers. App usage uses the existing skill's top five rows. App crash charts rank up to ten apps by recorded crash count, show the requested window and Application log coverage, and omit hangs. Chart points stay local and are saved with the reply. Free-space and user-supplied data charts are future extensions.
