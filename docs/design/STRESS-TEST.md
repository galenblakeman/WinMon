# Standalone stress test

Open **Tools → CPU/GPU stress test…** from the full WinMon window or run `WinMon.exe --stress-test`. The desktop executable starts an independent window with a taskbar entry and activates it on repeat launches. Closing the main monitor leaves the test running. Closing the test window ends the workload.

## Setup, run and results

Choose CPU + GPU, CPU or GPU, then select the hardware adapter and duration as applicable. WinMon defaults to CPU + GPU when it finds a compatible GPU and CPU otherwise. The default duration is one minute. CPU load ramps automatically to one worker per logical processor available to the process during the first five seconds of a normal run, then holds until completion or Stop. GPU use targets a single hardware adapter. A live preview of the GPU workload sits to the right of the configuration. The readings and utilization chart are below, and the timer and Stop control stay in the footer. Each run retains its chart and peak utilization and temperature until the user starts another run or selects a different workload or adapter. Missing readings appear as unavailable. WinMon labels the reason the run ended.

Temperature limits are optional and use the saved display unit. A limit requires a fresh reading. Reaching the limit or losing the fresh reading stops the run. CPU package temperature requires the optional sensor service to be enabled and reporting. The chart and live readout can hold a CPU temperature through two missed sensor updates for less than eight seconds, using the same policy as the main charts. Peak temperatures and stop limits use fresh readings. GPU temperature depends on the driver supplying readings for the selected adapter. Available readings automatically add a temperature axis on the right, in the saved Celsius or Fahrenheit unit. Both series share the same scale when available. CPU temperature uses a dashed line and GPU temperature uses a dotted line. The axis fits the recorded readings and any configured stop limits, which appear as labeled guides.

The window loads the saved WinMon appearance at startup. System tracks Windows light and dark changes live, and Windows high contrast takes precedence. Additional appearances use their shared colors on opaque surfaces in the independent window.

## Workload and lifetime

The bundled desktop executable assigns its worker process to a Windows job that terminates the worker when the window process exits or closes the job. The child waits for the parent to authorize it over redirected input. CPU workers execute bounded arithmetic batches on dedicated threads. GPU mode renders an animated wireframe shader to an offscreen Direct3D 11 target. The worker keeps up to four batches in flight. When the adapter supports Direct3D fences, the worker wakes as the oldest batch finishes and adjusts the size of new batches to match the adapter's throughput. It uses event-query polling on adapters that cannot create a fence. The worker samples the render at 512 × 288 up to eight times per second using a nonblocking staging read and publishes the latest frame through redirected output. It selects the hardware adapter by its current DXGI LUID. A graphics failure ends the whole run, including CPU workers in combined mode.

The window samples utilization on a background task. The GPU reading filters the Windows GPU Engine counters to the selected adapter's 3D engines. Temperatures use the existing Windows GPU thermal reader and optional WinMon sensor service. The background safety monitor checks each configured temperature limit and requests worker cancellation if four seconds pass without a fresh sample, even when the window stops responding.

Results show separate versioned throughput scores. CPU uses millions of completed arithmetic iterations per minute, summed across workers. GPU uses billions of workload pixels per minute, based on draw batches confirmed complete on the selected adapter. The measurement starts after ramp-up and uses wall-clock time. Interrupted runs report the latest measured interval as partial when a work sample is available. Compare runs of the same mode and workload version.

## What landed

The standalone stress window puts the configuration on the left and the preview on the right. The configuration inputs are disabled during the run. GPU and combined runs show sampled frames from the offscreen render. CPU-only runs show a grid of measured utilization for each logical processor using the same once-per-second CPU sample as the chart. Both previews hold their last readings with the results. The GPU picker offers compatible DXGI hardware adapters by model name. Hover over the closed field to see the full model name when it is truncated.

Copy result captures the run outcome and elapsed time, workload and adapter, peak readings, and any available throughput scores as plain text.

Stress telemetry reads the same total and per-processor CPU counters as live monitoring. Its sampler skips process and window enumeration because the stress window only needs CPU utilization.

The stress smoke captures WPF content in Dark and Light and verifies CPU load after ramp-up, completion, and Stop. On a compatible adapter it also checks that the preview updates in GPU-only and combined runs. It checks the selected adapter's 3D counter filtered to the worker process, with a target of at least 85% utilization in at least 80% of samples after warmup.
