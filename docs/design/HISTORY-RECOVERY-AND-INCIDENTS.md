# History recovery and saved incident discovery

## Detailed history

The existing **Keep history across restarts** preference enables a desktop checkpoint roughly every minute during sampling. The desktop reuses the normal-restart archive, with the same size, retention, and investigation budgets. It takes an immutable snapshot on the dispatcher, then serializes it on the thread pool. One writer owns updates and deletion. A later save replaces the prior complete file only when the new archive succeeds. Disabling the preference queues removal after any in-flight write.

The desktop restores only observations still within retention and retains the file as a recovery point. Startup removes temporary files left by interrupted writes. The normal and sign-out saves use the same writer. The chart uses its existing gap behavior when the restored and new observations are separated.

## Saved incidents and MCP

The **Saved incidents** tab lists the newest 200 bundles by file modification time in the configured automatic capture folder. Directory enumeration and preview loading run off the dispatcher. Selecting a bundle shows the recorded time, trigger or metric, target when available, and recorded Windows event coverage. Opening it uses the existing incident viewer at the saved selection. New automatic captures store their rule metadata using the existing optional trigger field. For earlier bundles without that field, the preview shows the recorded resource metric.

MCP accepts either an explicit local incident file or a capture-folder override for timestamp searches. File analysis uses only the supplied recording, defaults to its selected observation, and reports repeated wall-clock times as ambiguous when an explicit time matches more than one recording segment. Folder searches reuse the existing bounded lookup and local fallback sources.

## What landed

The desktop uses the existing checkpoint file format and preference. Double-click, Enter, or **Open detailed history** opens a listed recording. The list shows file modification time before loading a preview, which avoids decoding all recordings to populate the tab. MCP preserves existing diagnosis behavior when neither path argument is supplied. [Checkpoint measurements](../PERFORMANCE-HISTORY.md#detailed-history-checkpoints-december-3-2026)
