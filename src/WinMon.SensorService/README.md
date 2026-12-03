# Optional CPU sensor service

`WinMonSensorMonitor` is a separate, demand-start LocalSystem service. It uses locked LibreHardwareMonitorLib 0.9.6 for CPU, motherboard, and GPU telemetry, and the Windows NVMe health-log query for storage. The WPF app, portable core, CLI and MCP do not load the hardware library.

The service accepts only provisioned Windows SIDs over `WinMonSensorMonitor.v1`. Authentication, pipe creation, process/policy protection and signed setup share the network service infrastructure; each service retains its own endpoint, protected install directory, allow-list, registration and log files.

One serialized acquisition worker owns each provider lifetime. It opens on the first lease, samples every two seconds and drains after a two-second idle grace. The worker publishes each CPU pass before reading motherboard and GPU sensors. Each operation has a ten-second watchdog. A peripheral timeout preserves the CPU pass until it expires, and a safe retry skips the timed-out category until the service restarts. Late results cannot publish. Safe returned CPU failures retry after thirty seconds. Cleanup that exceeds its recovery budget requires a service restart. Suspend invalidates the generation before close, and resume waits for prior cleanup.

Windows NVMe health logs refresh separately. One in-flight storage read can outlive a collector lease, and its data is used only by the collector that requested it. Drive-letter mappings are rechecked by volume GUID and disk number. Once discovery invalidates a mapping, the next snapshot request omits its old readings even if the CPU pass is still current. Optional snapshot revisions carry peripheral additions and storage removals without counting as extra CPU passes.

Selection preserves the actual sensor name and fixes hardware/sensor identity for the generation. The provider resets public sensor extrema before an update and requires evidence that the library assigned a valid value during that pass. Unchanged assigned readings remain usable; retained getter values without assignment are unavailable. This is a library-observation contract, not independent proof of native temperature accuracy.

Production installation uses `WinMon.SensorSetup`, the signed sensor bundle and explicit user approval from desktop Settings → Services or the signed desktop installer. Both routes install official PawnIO when missing. Settings uses the same administrator approval for PawnIO and the sensor service, and asks the user to restart and retry if PawnIO reports that a restart is required. Removal preserves PawnIO and network monitoring. Unsigned development builds cannot provision the service. Store builds hide the feature and reject embedded setup bundles.

The desktop commits setup after the service returns a completed sampling pass. Settings offers Repair when collector recovery requires restarting the service.

For native provider investigation without installing a service, run the [provider probe](../../tools/CpuTemperatureProbe/README.md). Do not run this executable as an ordinary console process: it accepts no arguments and starts only through SCM as the provisioned LocalSystem service.

See [the design and acceptance record](../../docs/design/HARDWARE-SENSORS.md) and [third-party notices](THIRD-PARTY-NOTICES.md). AMD/Intel physical accuracy, HVCI/coexistence and signed clean-machine setup remain separate acceptance work.
