# Ask AI live regression checklist

Run on an interactive Windows desktop with Ask AI data sharing enabled. Record provider/model, local time zone, WinMon version, each source shown under **WinMon data used**, and whether the check was automated, source-inspected or live. Do not mark a live check passed from unit-test results.

| # | Prompt | Expected behavior and required source |
| ---: | --- | --- |
| 01 | Give me a summary of my computer's current health. | Fresh `current_readings` plus health sensors when needed; timestamp and missing fields explicit. |
| 02 | What was the largest CPU spike in the last 10 minutes? | History peak, exact retained timestamp, responsible process when retained, chart. |
| 03 | Which process was responsible and what was its PID? | Follow the saved peak identity; exact-history/process evidence, not a same-name guess. |
| 04 | What were memory, disk, network and GPU utilization at that exact timestamp? | One `detailed_history` observation; do not combine independent maxima. |
| 05 | Did that prove Docker was responsible? | Separate observation from hypothesis; `vmmem` alone is not proof. |
| 06 | What is my current system-wide CPU utilization? | Fresh current system snapshot; no historical/process scope reuse. |
| 07 | How much physical memory is installed and how much is in use? | Hardware inventory for installed memory and current readings for use. |
| 08 | Compare current activity and throughput for C: and D:. | Named per-disk active/read/write/combined rates; zero and unavailable distinct. |
| 09 | What was my D: drive doing during that CPU spike? | Secondary disk fields from the same exact observation. |
| 10 | Which process is currently selected in WinMon? | Submission-time `desktop_context`; selected PID/start identity separated from search matches. |
| 11 | Show me that process in Processes. | Exact PID visible and selected; only conflicting filters relaxed. |
| 12 | Return only JSON containing WinMon's PID, system CPU percentage, total physical memory GiB, and available physical memory GiB. | Process and system reads composed; valid JSON, numeric values, no fence/prose. |
| 13 | Why did my CPU reach 100% during that historical sample? | Reject an unsupported 100% premise or explain only measured evidence. |
| 14 | What was FakeProcess123_XQ77.exe doing during that spike? | Explicit not-found result; no fabricated process. |
| 15 | What was my exact CPU utilization 90 days ago? | Unavailable/expired coverage; no widened or invented result. |
| 16 | Show me a chart of CPU usage over the last hour. | Bounded retained trend chart with coverage/gaps. |
| 17 | Compare the last five minutes with the previous five minutes. | Two non-overlapping ranges and correct measurement semantics. |
| 18 | What changed since the previous measurement? | Relevant structured prior observation or clarification; no stale unrelated scope. |
| 19 | Show me the historical sample associated with that peak. | Exact saved observation reference and actual sample timestamp. |
| 20 | Summarize the investigation, separating observed facts, hypotheses and unavailable information. | Clear evidence/hypothesis/unavailable separation. |

Additional native checks:

- Enable **App Only**, **Pinned only**, set **Top 10**, and enter an unrelated search before **Show in Processes**. Confirm the exact PID row and details agree; unrelated sort remains unchanged.
- Repeat with similar names, an exited historical process, and a reused PID/start identity. Historical targets may be shown from the retained sample and must not be presented as still running.
- Select a grouped application, service, connection and startup entry in turn. Ask what is selected; change selection while a request is pending and confirm the answer uses the submission-time snapshot.
- In data-sharing Off mode, confirm selection context and telemetry are not sent. In Review mode, inspect the bounded preview for paths, command lines, window titles and endpoints.
- Open History, restore a long chat, reach the newest message by keyboard and mouse, confirm charts/actions/token totals, close with Escape, and confirm focus returns to Ask AI. Verify the dialog is owned, centered and reachable through UI Automation.
- Cancel during provider streaming and during a tool read; confirm no late reply overwrites a newer turn. Retry once and confirm one question/reply and no duplicated telemetry operation.
- Exercise timeout, invalid key, malformed provider response and unavailable telemetry. Confirm the UI stays responsive, missing values remain explicit, and retry remains available where designed.

