# GPU memory per process

Status: implemented, 2026-12-24.

WinMon shows how full the GPU's memory is, but not which process fills it. Windows publishes that per process, and WinMon already runs the PDH query next to it.

## Which counter

`\GPU Process Memory(*)` has one instance per process and adapter, named `pid_N_luid_0xH_0xL_phys_N`. Use **Local Usage**, not Dedicated Usage.

Measured on 2026-12-24 with an RTX 5080 (16 GB, 57 processes) and an AMD integrated GPU:

| Reading on the RTX 5080 | MB |
| --- | --- |
| Adapter dedicated usage (what the GPU tile shows) | 14,570 |
| Sum of process Local Usage | 13,530 |
| Sum of process Dedicated Usage | 21,375, more than the card has |

| Process | Dedicated | Local |
| --- | --- | --- |
| llama-server | 11,786 | 11,786 |
| dwm | 7,349 | 1,038 |
| RemoteDesktopManager | 359 | 32 |
| explorer | 255 | 63 |

- Dedicated Usage ranks `dwm` at 7 GB, which cannot be true beside an 11.8 GB model on this card. The likely cause is surfaces shared with other processes; that is inferred, not confirmed.
- Local Usage stays below the adapter total, so a remainder can be shown honestly.
- Task Manager's "Dedicated GPU memory" column is expected to follow Dedicated Usage, so some rows will differ from it. The tooltip says so.
- On the integrated GPU, Local Usage was dedicated plus shared (15 + 34 = 49 MB). That is the useful number there, because its memory is system RAM.

Timed over 60 passes, the adapter counters alone took a median of 0.05 ms, and 0.13 ms with Local Usage added. The existing GPU Engine query took about 1.0 ms.

## Capture

- Add Local Usage to the query `WindowsGpuMemory` already owns. An unavailable counter disables only this reading, like the shared-memory counter.
- Keep the reading for the adapter the GPU tile shows, so rows compare with its used / total. Memory on different adapters is never summed.
- Add `ulong? GpuMemoryBytes` to `ProcessUsage`. A process without a valid instance shows a dash, not zero.
- **Lifetime check.** GPU % requires opening the process after collection. Without elevation that fails for `dwm` and `csrss`, and `dwm` was the second-largest user here. Memory is a current level, not a rate, so reject it only when the creation time can be read and differs. A PID reused by a protected process between the two reads could be wrong for one sample. Reuse the handle opened for GPU %.
- `ProcessRetention.Compact` must keep processes with a GPU memory reading. `dwm` has one without a GPU %.
- Restart history moves from format 8 to 9 with one nullable field and a fixture. Older files load with the reading unavailable.
- Trend and background collection skip it, as they skip per-process GPU %.

## Where it appears

1. **Processes, new "GPU mem" column** right after Memory, so system and GPU memory read side by side, with a matching Sort by entry. The Memory column keeps its name: the gauge, Services and Task Manager use it, and on integrated graphics GPU memory is system memory. The history sparkline follows the sort, which makes a leak visible. Values use `TableMetricText.Memory`.
2. **Narrow windows.** A ninth column does not fit beside readable names below a list width of 810 DIPs. GPU mem is hidden there, and takes the place of Handles while the list is sorted by it.
3. **GPU details, "Most GPU memory"** under Busiest process, because the largest holder is often idle.
4. **Properties and Copy details**, a GPU memory line after GPU.

Grouped rows sum their current members. Other processes sums the unlisted ones. Neither is adjusted for surfaces that processes share.

## Alternatives

- **Stacked under GPU %.** Fits every width without a column, but has no header to sort by and is hard to compare down the list.
- **Breakdown in GPU Focus.** The best answer to "what fills my VRAM", but a new view. Add it later if the column is not enough.
- **Vendor libraries (NVML, ADLX).** A dependency per vendor for a number Windows already gives.

## Later

- Per-process Non Local Usage, which shows VRAM spilling into system RAM. llama-server had 1.1 GB there.
- Capture rules on a process's GPU memory.

## What landed

The capture, column, sort, GPU details line and Properties line follow the design. Differences:

- The first draft put the column after GPU and let it replace GPU in narrow windows. It moved beside Memory and replaces Handles instead, so GPU % stays visible.
- The hiding threshold is 810 DIPs, not the existing 720 narrow threshold. Between the two, a ninth column would leave names less room than the 600 DIP window does.
- **GPU mem** is last in Sort by. `ProcessSort` is stored as a number by the CLI, so the new value had to go at the end.
- The **Top processes** chart and **Copy capture** also show GPU memory.
- `ProcessRetention.Compact` keeps only readings above zero, since most processes with a counter instance hold none.

### CSV, CLI, MCP and Ask AI

Added the same day, from the reading already collected:

- **CSV:** process samples end with `gpu_memory_bytes`. It is last so that existing column positions do not move.
- **CLI:** Processes has a GPU mem column, sorted with **7**. `watch` and `snapshot` accept `--sort gpu-memory`, and snapshot JSON has `gpuMemoryBytes`.
- **MCP:** process results have `gpuMemoryBytes`, `list_processes` and `get_performance_history` sort by `gpu-memory`, and `sample_performance` reports `processGpuMemoryBytes`.
- **Ask AI:** the GPU Memory reading lists the five apps using the most. It extends that reading instead of adding a ranking metric, so local models need no new argument. Process details, process history and detailed history include the value. "Which app is using the most GPU memory?" used to rank system memory and now reads GPU memory.

The small model's training and test readings have no per-process GPU memory yet, so its recorded scores still describe the older reading.

## Checks

Results on 2026-12-24: a process that allocated 512 MiB of Direct3D 11 buffers rose from 12.9 to 525.0 MiB on the RTX 5080. On the AMD integrated GPU it rose from 3.8 to 775.8 MiB; the extra is probably the driver's upload copies, which also sit in system RAM there. Intel graphics are untested.

- Unit tests: instance parsing, adapter filter, missing and invalid readings, the lifetime rule, group sums, ranking, retention, and format 8 and 9 history.
- Allocate a known block of GPU memory and confirm the row rises by that amount, on NVIDIA and on the integrated GPU.
- Smoke modes covering Processes at wide and 600 DIP widths, and GPU details.
- Before and after benchmark, recorded in [performance history](../PERFORMANCE-HISTORY.md).
