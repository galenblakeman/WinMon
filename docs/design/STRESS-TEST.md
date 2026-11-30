# Standalone stress test

Open **Tools → Stress Test…** from the full WinMon window or run `WinMon.exe --stress-test`. The desktop executable starts an independent window with a taskbar entry and activates it on repeat launches. Closing the main monitor leaves the test running. Closing the test window ends the workload.

## Setup, run and results

Choose CPU, GPU or both, then select the worker count, hardware adapter and duration as applicable. The default is one minute with half the logical processors, rounded down with a minimum of one. GPU use targets a single hardware adapter. The chart identifies CPU and 3D GPU utilization using the WinMon chart palette. Each run retains its chart and peak utilization and temperature until the user starts another run or selects a different workload or adapter. Missing readings appear as unavailable. WinMon labels the reason the run ended.

Temperature limits are optional and use the saved display unit. A limit requires a live reading. Reaching the limit or losing the enabled sensor stops the run. CPU package temperature requires the optional sensor service to be enabled and reporting. GPU temperature depends on the driver supplying readings for the selected adapter.

The window loads the saved WinMon appearance at startup. System tracks Windows light and dark changes live, and Windows high contrast takes precedence. Additional appearances use their shared colors on opaque surfaces in the independent window.

## Workload and lifetime

The bundled desktop executable starts itself in worker mode after assigning it to a Windows job that terminates the worker when the window process exits or closes the job. The child waits for the parent to authorize it over redirected input. CPU workers execute bounded arithmetic batches on dedicated threads. GPU mode renders eight draws per batch to an offscreen Direct3D 11 target. It keeps up to four batches in flight and waits for the oldest event query when the queue is full. The worker selects the hardware adapter by its current DXGI LUID. A graphics failure ends the whole run, including CPU workers in combined mode.

The window samples utilization on a background task. The GPU reading filters the Windows GPU Engine counters to the selected adapter's 3D engines. Temperatures use the existing Windows GPU thermal reader and optional WinMon sensor service.

## What landed

The standalone window, bundled worker, shared appearance, live chart, temperature limits and results are implemented. A single entry in the full window's Tools menu opens it. The first release offers DXGI hardware adapters with a compatible Direct3D feature level on their primary physical index and uses explicit durations up to 30 minutes. The GPU picker shows model names in the list and in the closed field. Hover over the field to see the full model name when it is truncated. The stress smoke captures WPF content in Dark and Light and checks actual CPU completion and Stop. It also runs GPU-only and combined workloads when a hardware adapter is available.
