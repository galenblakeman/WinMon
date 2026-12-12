# Fan selection for expanded metrics

Add an **Expanded metrics** group to **Settings → Hardware Sensors** with two single-select fields, **CPU fan** and **GPU fan**. Keep the controls next to the sensor setup and status that explain where readings come from. Both fields default to **Automatic**, and the existing Settings Save and Cancel actions apply. Show the monitored GPU adapter name beside the GPU field so the user knows which gauge will display the chosen reading.

| Field | Automatic | Other choices |
| --- | --- | --- |
| CPU fan | Use the first motherboard fan WinMon classifies as a CPU fan, as today. | Any reported motherboard fan channel, including system and pump headers. List CPU-labeled channels first. |
| GPU fan | Use the current adapter-level RPM from the Windows graphics driver, as today. | Any fan or pump RPM channel WinMon detects in the system. Group choices by source hardware, including the motherboard and any GPU with reported fan channels. |

On a shared liquid-cooling loop, select **AIO PUMP** for CPU and **CHA FAN 2** for GPU when that header reads the radiator fans. Both rows can also show **AIO PUMP**. Each row independently selects one RPM channel. Use the reported names and add a channel identifier when names collide within the same hardware group. Where only Automatic is available, show why in a short status below the field. A saved unavailable channel remains visible in the picker and can be replaced or reset to Automatic.

## In the expanded metrics

Show one **Fan** row under each gauge in both Full and Compact. Manual and automatic readings keep the last valid RPM, including **0 RPM**, through two missed readings and until eight seconds after the last valid reading. After the hold expires, show **—** and, for a manual selection, the chosen channel's name plus **Unavailable** in the tooltip and accessible text. Resume showing RPM when fresh data returns. For available manual channels, the tooltip and accessible text identify the channel alongside its reading. Keep the short visible label so long sensor names fit at minimum window width.

## Saving and identifying channels

- Save one CPU channel selection and one selection per GPU adapter. Missing preferences resolve to Automatic. Save refreshes the expanded metrics. Cancel discards changes.
- In Settings, use the explicit GPU selected in the Devices page, including unsaved changes. When Devices is set to Automatic, use the active GPU captured when Settings opened. If there is no eligible GPU, explain that in the fan picker until one is selected or detected on reopen. The running gauge resolves preferences against the adapter it is displaying, so switching adapters restores each adapter's saved choice or uses Automatic for a new adapter. For a manual choice, read RPM from the saved source channel across the system, even when the source hardware differs from the monitored adapter.
- Carry an optional provider channel identifier through the sensor service payload. Qualify it with the source hardware identity and use that pair for persistence. Store the GPU preference under the monitored adapter ID. The current fan payloads carry display names, GPU target IDs where applicable, and readings. Confirm identifier stability across service restarts on hardware before relying on it. Keep older service payloads compatible by offering Automatic and retaining any saved channel until it can be matched again.
- Populate choices from reported channels independently of RPM value and keep the list stable while the user navigates it. A temporary loss of data should preserve the user's saved channel and its last-known label. Localize the controls and status text while displaying the provider's original channel names.

## Acceptance

- Save different CPU and GPU channels, restart WinMon, and check the saved RPM source in Full and Compact. Cancel a subsequent change and confirm the previous selection still applies.
- On a shared-loop fixture, assign the pump to CPU and a motherboard radiator fan channel to GPU. Then assign the same pump to both and confirm both rows show its RPM.
- Exercise duplicate names, a fresh zero, a stale reading, a missing selected channel, and its return. Verify an older service still provides the Automatic behavior.
- Switch between two GPUs, including with a Devices change pending in Settings, and verify each choice applies only to its adapter.
- Check keyboard selection, focus and accessible names. Inspect Settings with long labels and expanded metrics at minimum width.

## Implementation

The pickers use the optional channel IDs added to the existing motherboard and GPU sensor records. The GPU picker orders choices by source and prefixes each item with its source hardware name. Older sensor services continue to supply Automatic readings. The gauge smoke fixture exercises a shared motherboard pump, separate radiator RPM, and unavailable readings in Full and Compact. Physical validation of channel identifiers across service restarts remains pending.

The display hold uses sensor service sequence numbers for motherboard and per-channel GPU fans. Revisions of the same sequence share one pass. A new service generation or disconnect clears those readings. Automatic GPU RPM uses live Windows GPU samples and resets on adapter change. Samples, Settings and capture consumers continue to use fresh readings.
