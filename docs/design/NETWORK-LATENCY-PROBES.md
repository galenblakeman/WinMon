# Network latency probes

Desktop Preferences accepts up to three distinct hostnames or IP addresses under **Monitored devices → Network**. The empty target field shows `8.8.8.8` as a visual example without saving it as a target. Recording starts only with the explicit checkbox enabled. The collector uses Windows ICMP echo with a one-second reply deadline and at least five seconds between starts across all targets. It rotates the targets and allows one outstanding operation. A settings change discards a pending result from the previous configuration. The probe runs outside the sampling thread. Windows chooses the outgoing route.

Each completed outcome joins one resource sample. A successful reply includes round-trip milliseconds. A reply deadline produces a timeout. DNS failures, unreachable destinations and other unsuccessful results are unavailable. Detailed History displays the most recent probe within five seconds of the selected network sample, with its observation time. Timeout markers link to their observations.

Longer trends keeps per-target minute totals and average and peak reply latency in an optional payload beside the traffic measurements. This payload counts attempts rather than seconds. An observation stamped exactly on a minute boundary belongs to the minute that just ended. Timeout ticks mark the corresponding traffic minutes. Local archive bounds limit retained minutes, targets per minute and counts per target.

## What landed

Detailed observations survive restart in format 6 and can be included in incident files. The current reader still loads older formats. The network views combine traffic, RTT and outcome counts in their selection details. The probe uses the cancellation-aware .NET 10 Ping API. [Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/api/system.net.networkinformation.ping.sendpingasync?view=net-10.0)
