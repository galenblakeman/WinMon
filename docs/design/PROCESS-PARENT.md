# Parent process in Properties

Ask AI and MCP name the process that started another one. Process Properties and Copy details did not.

## Design

- Individual processes gain a **Parent process** line after **Started**. Groups have no single parent, so they omit it.
- The parent PID and creation time are already in every sample, so nothing new is read from Windows.
- Windows keeps a parent's PID after the parent exits and may give that PID to another process. A match counts only
  when it was created before the child. A later process with the same PID means the parent has exited.
- The line reads `name · PID`, `PID · no longer running`, or a missing reading.
- The reading is missing when the sample cannot prove either case: an unknown creation time, or a compacted sample
  without the parent. Compacted history drops idle processes, so absence there is not proof of exit.
- Live details use the newest full sample. History uses the selected sample only.

## What landed

Everything above. `ProcessParent.Find` holds the rule, and Ask AI now uses it as well. Ask AI previously accepted a
parent whose creation time was unknown; it now reports that parent as unavailable.
