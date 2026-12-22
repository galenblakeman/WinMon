# Process tree and End process tree

Processes could list individual processes or group them by executable. It could not show which process started another,
or end a process together with what it started.

## Design

- **Tree** joins **Individual** and **Grouped**. It places each process under the parent that started it.
- The links use the rule in [Parent process in Properties](PROCESS-PARENT.md): a parent must have started before its
  child, so a reused PID never links two processes. A process without a proven running parent is at the top level.
- The tree uses the ranking the other modes use. Siblings follow the best-ranked process in their branch, so the
  selected sort still brings busy branches to the top.
- It lists every running process, so **Top** is unavailable in this mode. A branch can be collapsed.
- Search, **App Only** and **Pinned only** keep the parents of each match, so its place stays visible. A search shows
  every branch open. Pins stay in place in the tree instead of moving above it, because a row cannot appear twice.
- History keeps showing groups. Compacted samples drop idle processes, so they cannot prove a full tree.
- The choice is a new optional setting. Older settings files open unchanged.

**End process tree** is in the row menu and in **More**, in Individual and Tree, when the process has running children.

- The list comes from the newest full sample and holds the process and all its running descendants.
- The rules for groups apply: if any member is WinMon, a system process or unidentified, the action is unavailable.
- Before the confirmation, WinMon opens each process. If Windows marks one as critical, or WinMon cannot open it, nothing
  is ended and the message names those processes. This avoids ending the children of a process that has to stay.
- The confirmation lists each process with its PID, indented by level. Only those processes are ended.
- After confirmation, `ProcessTerminator.End` checks creation time, exit and critical status again on the handle it
  ends, one process at a time, parents first. Any failures are listed afterwards.
- Children started after the list was made are not ended. The confirmation says so.

## What landed

The tree and **End process tree** work as designed, with these details settled while building:

- The menu entry is available only when the process has at least one running descendant.
- A pinned process that has exited is not shown in the tree, because it has no provable place there. Individual still
  lists it.
- In a narrow window the tree leaves out the History column. Without that space, German names at 600 DIPs were cut to a
  few letters at the third level.
- Left and Right on a focused row close and open its branch, as in other Windows trees.
- Listing 850 processes as a tree takes about 4% longer per refresh than listing them in Individual. See
  [the measurements](../PERFORMANCE-HISTORY.md#process-tree-and-service-startup-types-december-22-2026).
- An integration test starts a command prompt with a child process, ends that tree and checks that both have exited. The
  refusal for critical processes is tested on the rule, not by trying to end one.
