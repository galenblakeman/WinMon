# Ponytail audit

Audit date: December 22, 2026. Audited commit: `6d88f7c8`. All line numbers refer to that commit.

This is the fourth audit. It replaces the third, which is in Git history at `faba9662`. The [remediation record](ponytail-remediation.md) describes the work done on the third audit, and the finding IDs in it are from that audit. IDs here start with `A4-` so the two sets cannot be confused.

## Executive summary

| Measure | Result |
|---|---:|
| Projects discovered | 32 |
| Projects audited | 32 |
| P1 findings | 0 |
| P2 findings | 22 |
| P3 findings | 110 |
| Total findings | 132 |

The 32 projects are 31 project files and one file-based app. Shared test sources, installers and release scripts were audited as two more groups.

The production code has no large structural problem, so there is no P1 finding. Most findings are repeated code, tests that a later test already covers, and members that only tests use. MonCore.Ai, MonCore.Headless, MonCore.Terminal, MonCore.Mcp and both small setup helpers have no findings.

The largest repository-wide opportunities are:

1. **Decide whether the network probe still needs its capture half (A4-NP-1).** The shipping collector's own test now covers the same accounting. Removing the capture half would delete about 900 lines. This needs the owner's decision.
2. **Remove test code that no longer earns its place.** Prepared fixtures that nothing calls, tests that a later test repeats, and tests that expect a `NullReferenceException` are spread over most test projects (A4-WT-1, A4-WT-2, A4-MT-1, A4-MCT-1, A4-MWT-1). Seven window fixtures also share one copied dialog watcher (A4-WT-4).
3. **Share the table row style and the network quality message (A4-WA-1, A4-WA-4).** The copies have already drifted. The focus outline differs between tables, and the quality copies disagree on which problem to report first.
4. **Send installer text from one source (A4-IN-1).** Each string passes through a lookup, a compiler define, a guard and a test fixture, all kept in step by hand.
5. **Use one busy lock in Settings (A4-WA-5).** Three copies exist, and Ctrl+Tab checks only one of them.

Items 3 and 5 also correct small behaviour differences. Two low-priority test findings do the same. A4-WT-13 covers small graphs that draw nothing for their first readings. A4-SH-2 covers an update check that accepts a hash with a line feed at the end. The later file check still rejects that download, so it is not a security hole.

## Project summary

| Project | P1 | P2 | P3 | Total | Status |
|---|---:|---:|---:|---:|---|
| MonCore | 0 | 0 | 4 | 4 | Audited |
| MonCore.Ai | 0 | 0 | 0 | 0 | Audited |
| MonCore.Windows | 0 | 3 | 7 | 10 | Audited |
| MonCore.Headless | 0 | 0 | 0 | 0 | Audited |
| MonCore.Terminal | 0 | 0 | 0 | 0 | Audited |
| MonCore.Mcp | 0 | 0 | 0 | 0 | Audited |
| WinMon | 0 | 6 | 33 | 39 | Audited |
| WinMon.Cli | 0 | 0 | 6 | 6 | Audited |
| WinMon.Mcp | 0 | 2 | 8 | 10 | Audited |
| WinMon.NetworkService | 0 | 0 | 2 | 2 | Audited |
| WinMon.NetworkSetup | 0 | 0 | 2 | 2 | Audited |
| WinMon.SensorService | 0 | 1 | 0 | 1 | Audited |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionService | 0 | 0 | 1 | 1 | Audited |
| WinMon.CollectionSetup | 0 | 0 | 0 | 0 | Audited |
| CpuTemperatureProbe | 0 | 0 | 0 | 0 | Audited |
| TemperatureProbe | 0 | 0 | 0 | 0 | Audited |
| WinMon.NetworkProbe | 0 | 1 | 1 | 2 | Audited |
| WinMon.Performance | 0 | 0 | 1 | 1 | Audited |
| WinMon.AppExitHost | 0 | 0 | 1 | 1 | Audited |
| MonCore.Tests | 0 | 1 | 5 | 6 | Audited |
| MonCore.Windows.Tests | 0 | 1 | 5 | 6 | Audited |
| MonCore.Headless.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.Tests | 0 | 4 | 11 | 15 | Audited |
| tests/Shared (linked sources) | 0 | 0 | 2 | 2 | Audited |
| WinMon.Cli.Tests | 0 | 0 | 2 | 2 | Audited |
| WinMon.Mcp.Tests | 0 | 1 | 3 | 4 | Audited |
| WinMon.NetworkService.Tests | 0 | 0 | 3 | 3 | Audited |
| WinMon.NetworkSetup.Tests | 0 | 0 | 5 | 5 | Audited |
| WinMon.NetworkProbe.Tests | 0 | 0 | 1 | 1 | Audited |
| WinMon.SensorService.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.SensorSetup.Tests | 0 | 0 | 0 | 0 | Audited |
| WinMon.CollectionSetup.Tests | 0 | 0 | 1 | 1 | Audited |
| Installers and tooling | 0 | 2 | 6 | 8 | Audited |
| **Total** | **0** | **22** | **110** | **132** | **All audited** |

## Method

- The root `AGENTS.md` is the only one in the repository. `CLAUDE.md` imports it. Every auditor worked under its rules.
- The Ponytail Audit skill is not installed on this machine, and no plugin or skill catalog available to the session had it. The auditors applied the criteria in the request directly. They looked for code to delete, code that .NET already provides, features nobody uses, and logic that can be shorter.
- Nine auditors worked in parallel, and each project had one owner. WinMon was split between three auditors by folder.
- A script checked that every cited file and line contains the quoted code at the audited commit. A second reader checked a sample of findings from every auditor against the code, including most P2 findings.
- No build, test, installer or benchmark was run. Line savings and time savings are estimates from reading the code and existing results.
- MonCore libraries ship as packages to other apps, so a public member without a caller here was not treated as unused.

Effort is **S** (under 1 hour), **M** (1–4 hours) or **L** (more than 4 hours).

## Detailed findings by project

### MonCore

Portable monitoring library: samples, history, ranking, usage, rules, incident recordings and archives. MonitorSession owns the sampling loop, queue and histories. The rest is immutable records plus static query and archive code that every host shares.

**Target:** net10.0  
**Dependencies:** None outside the .NET base library.

#### A4-MC-1 · P3 · The bounded JSON array and list converters are copies, and their Write methods never run

- **Location:** `src/MonCore/Monitoring/BoundedArrayJsonConverter.cs:30`, `:7`, `:22`, `:45`; `src/MonCore/Monitoring/UsageArchive.cs:246`, `:247`
- **Description:** BoundedListJsonConverter repeats the read loop and the write loop of BoundedArrayJsonConverter. Only the return type and one word of the error text differ. Both classes also write JSON, but no caller saves with options that contain them.
- **Why it is unnecessary:** A search of src, tests and tools finds eight registrations: six for arrays and two for lists. All of them are on load paths: IncidentRecording.LoadJson, ResourceTrendArchive.LoadAsync, RestartHistory.ReadInvestigation, RollingUsageArchive.LoadAsync and UsageArchive.LoadAsync. The save paths use InvestigationHistory.Json, ResourceTrendJson or no options.
- **Recommendation:** Move the read loop into one static method that returns List<T>. The array converter returns ToArray() on it and the list converter returns it as is. Make both Write methods throw NotSupportedException.
- **Benefit:** Removes about 18 of the 51 lines and leaves one copy of the limit check.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The classes are internal and the limits do not change. A future save that used these options would fail at once instead of working.
- **Validation:** Each JsonSerializerOptions that receives a converter was traced to its use, and all are deserialization. The strongest objection is that the two types bind to different declared types, so both must exist. That is true, but they do not each need their own loop.

#### A4-MC-2 · P3 · Incident validation builds four throwaway frames per observation to check process lists

- **Location:** `src/MonCore/Monitoring/IncidentRecording.cs:230`, `:232`, `:234`, `:236`; `src/MonCore/Monitoring/InvestigationHistory.cs:71`, `:84`
- **Description:** ValidObservationCollections wraps each process list in a new InvestigationHistory.Frame, with a sample key and nulls for the other fields, only to reach the process and network checks behind InvestigationHistory.Valid.
- **Why it is unnecessary:** Valid runs five independent checks and treats null as valid. The first frame therefore uses only ValidOwners and ValidNetwork, and the other three use only ValidOwners. The frame key is never read by any check.
- **Recommendation:** Make ValidOwners and ValidNetwork internal and call them directly: ValidOwners for Processes, Owners, Started and Stopped, and ValidNetwork for Network.
- **Benefit:** About 8 fewer lines, and the code says what it checks. It also avoids four short-lived records per observation. A save validates once and a load twice, so loading a full 7,200-observation file creates 57,600 of them today.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The same checks run on the same values, and both types are in the same assembly.
- **Validation:** InvestigationHistory.Valid and all five helpers were read; none uses Key or ServicesAvailable. The strongest objection is that going through Valid would pick up a new Frame check automatically. The other Frame fields are always null here, so only changes to these two helpers matter, and those would still apply.

#### A4-MC-3 · P3 · Saturating addition of traffic bytes is written three times

- **Location:** `src/MonCore/Monitoring/ConnectionQuery.cs:432`; `src/MonCore/Monitoring/ConnectionTrafficTotals.cs:177`; `src/MonCore/Monitoring/AppTrafficArchive.cs:159`; `src/MonCore.Windows/Monitoring/BackgroundAppTraffic.cs:118`
- **Description:** ConnectionQuery, ConnectionTrafficTotals and AppTrafficArchive each have a private helper that adds two byte counts and stops at long.MaxValue. BackgroundAppTraffic in MonCore.Windows has a fourth copy.
- **Why it is unnecessary:** The four bodies are the same expression under the names SaturatingAdd, Add and Saturating. MonCore already exposes its internals to MonCore.Windows.
- **Recommendation:** Keep one internal static helper in MonCore and call it from all four files. Leave ProcessNetworkSession alone, because its version also reports whether it clipped.
- **Benefit:** Three fewer helpers, about 8 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. All callers pass non-negative counts and the result is identical.
- **Validation:** A search for 'long.MaxValue -' in src lists every copy. .NET has no built-in saturating add for a plain long, so a helper is still needed. The copies are tiny, which is why this is only P3.

#### A4-MC-4 · P3 · Leftover one-line forwarders and a counter that repeats a set's Count

- **Location:** `src/MonCore/Monitoring/InvestigationHistory.cs:134`; `src/MonCore/Monitoring/RestartHistory.cs:380`; `src/MonCore/Monitoring/ConnectionTrafficTotals.cs:158`; `src/MonCore/Monitoring/MonitorSession.cs:795`; `src/MonCore/Monitoring/UsageHistory.cs:324`
- **Description:** Align only calls Rebase. ConnectionTrafficTotals.Identity only returns reading.Identity. The private AttachNetworkOwners overload only adds the current timestamp for one caller. UsageHistory.Entry counts lifetimes by hand beside the HashSet that already knows the number.
- **Why it is unnecessary:** Align has one caller, RestartHistory line 380. Identity has two callers in its own file. The private overload has one caller, MonitorSession line 776. _lifetimes is increased only when _lifetimesSeen.Add succeeds, so it always equals _lifetimesSeen.Count.
- **Recommendation:** Call Rebase, reading.Identity and the three-argument AttachNetworkOwners directly, and pass _lifetimesSeen.Count to AppUsage.
- **Benefit:** About 13 fewer lines and one fewer field per usage entry.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. All four members are internal or private and the replacements are equivalent.
- **Validation:** Callers were searched in src, tests and tools. No test calls Align or the two-argument overload; tests call only the three-argument one. The argument _getTimestamp() is still evaluated before any cached state is touched, which the comment at line 800 requires.

**Considered and rejected**

- Freeze copies probe arrays on every trend snapshot: ResourceTrendSnapshotTests.ProbeArraysRemainIndependentAndLaterProbeReadingsAppearInNewSnapshots and an encoding test change the returned array and require later snapshots to be unaffected. NetworkProbes is a public array, so sharing it would break that contract. The second weak table was added on purpose in 3f07149f to validate those copies without allocating.
- ServiceTree keeps parallel dictionaries and spare stacks: This is documented reuse on a per-tick path.
- Archive aggregation differs between usage, rolling usage, traffic and trends: The bodies were read. They use different periods, limits and wire formats, and shared file code already lives in GzipJson and AtomicFile.
- RestartHistory.Save does not use AtomicFile: It needs a replaceable stream, a deadline check before the move, and must never throw.
- ProcessRanking has separate lifetime and executable paths: The code explains that exec can change an executable within a lifetime, and Windows keeps its allocation-free path.
- SortedDictionary.Last() walks every bucket in Prune: The call is guarded to run only after a clock change, and the comment says so.
- AlertRules and CaptureRules might duplicate each other: Both were read in full. They share ApplicationTarget for app matching, and no copied logic worth merging was found.
- IntervalReceivedBytes, IntervalSentBytes and ObservedMonotonicTimestamp have no reader here: They are public members of a package that MacMon and LnxMon use, and their comments describe native adapters.

### MonCore.Ai

Provider protocol, streamed tool calls, request budget and saved chats for Ask AI. AiProviderClient formats and streams one AiChatRequest per call. Hosts supply their own message types through two small interfaces.

**Target:** net10.0  
**Dependencies:** MonCore (project reference, or package in the shared build).

No supported finding.

**Considered and rejected**

- SseReader could be System.Net.ServerSentEvents.SseParser: The reader bounds single lines as well as the whole stream, returns each data line without waiting for a blank line, and accepts a final unterminated line. Tests cover the line limit and ignored comments.
- AiChatHistory.Write does not use AtomicFile: It sets the file time before the move, and delete and clear rely on the fixed .json.tmp name.
- AiPreferences has one switch per provider setting: The separate properties are the saved settings format, including files from older versions.
- AiToolCallReader reads Claude events twice: One pass checks and bounds tool arguments. The other keeps the exact turn, including thinking, that Claude needs replayed. Merging them saves very little.
- src/WinMon/Ai might still duplicate the shared project: No duplicate was found. WinMon sends through AiProviderClient, AiChatRequest and AiToolCallReader, and uses the shared history, context and budget types. AiClient only maps WinMon's data tool onto them.

### MonCore.Windows

Windows adapter for MonCore: native sampling, processes, services, startup items, event logs, hardware inventory, stress workloads and protected service pipes. WindowsFrameSource combines CPU, resource, service and connection samplers for MonitorSession. On-demand readers and the protected service client, host and setup wire code sit beside it.

**Target:** net10.0-windows (net10.0-windows10.0.17763.0 for Store builds)  
**Dependencies:** MonCore, MonCore.Headless, System.Management 10.0.15

#### A4-MW-1 · P2 · Three copies of the DXGI adapter enumeration

- **Location:** `src/MonCore.Windows/Monitoring/WindowsHardwareProbe.cs:59`, `:144`; `src/MonCore.Windows/Monitoring/WindowsGpuMemory.cs:100`, `:144`
- **Description:** WindowsHardwareProbe.Graphics, WindowsGpuMemory.ReadCapacities and WindowsGpuMemory.WithStressAdapter each create a DXGI factory, walk IDXGIFactory1::EnumAdapters1, read GetDesc1, test the software flag and release both COM objects. WindowsHardwareProbe also has its own copy of the vtable helper, both delegates, the 128-character description struct and the CreateDXGIFactory1 import.
- **Why it is unnecessary:** The three loops differ only in what they do with each adapter. A search of src for CreateDXGIFactory1 finds only these two files. The copies have already drifted in small ways: the probe stops at 64 adapters and the other two do not limit the loop, and the probe types the high LUID part as int while the memory reader uses uint.
- **Recommendation:** Keep one internal enumeration in WindowsGpuMemory, for example ForEachAdapter(Func<IntPtr, AdapterDescription, bool> visit), where false stops the walk. Write the three readers as callers. Delete the interop copy in WindowsHardwareProbe.
- **Benefit:** About 60 fewer lines: 28 of duplicate interop in the probe and about 17 of loop and release code in each of two callers. One place owns COM release and the adapter limit.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The slots, structure layout and IID are identical, and each caller keeps its own filter.
- **Validation:** Compared the three bodies and both struct layouts line by line. Strongest argument against: the callers need different data (memory sizes, PnP devices, or a live adapter pointer). That does not hold, because a callback that receives the adapter pointer and its description covers all three.

#### A4-MW-2 · P2 · Authenticode interop is declared twice

- **Location:** `src/MonCore.Windows/Monitoring/NetworkSetupPackage.cs:332`, `:305`; `src/MonCore.Windows/Monitoring/WindowsProcessDetailsReader.cs:417`, `:393`, `:377`
- **Description:** NetworkSetupPackage and WindowsProcessDetailsReader each declare WINTRUST_DATA with a 13-field constructor, WINTRUST_FILE_INFO and its unmanaged-memory owner, the provider certificate header, the verify action GUID, WinVerifyTrust and the three WTHelper imports. Both also walk provider, signer and certificate with the same three calls.
- **Why it is unnecessary:** This is the same pattern the third audit fixed for SCM (MW-2) and PDH (MW-3), but these two files were missed. The copies differ: the setup copy pins its imports to System32 and the process copy does not. CertificateContextHeader in WindowsProcessDetailsReader is dead: a search of src finds only its declaration there, and only NetworkSetupPackage uses its own copy.
- **Recommendation:** Move the shared types, imports and signer walk to one internal AuthenticodeNative.cs, with System32 search paths and a provider-flags parameter. Link that file in src/SetupHelper.props next to NetworkSetupPackage.cs. Keep the catalog code in WindowsProcessDetailsReader. Delete its unused CertificateContextHeader.
- **Benefit:** About 90 fewer lines, and one DLL search policy for signature checks.
- **Effort:** M (1–4 hours)
- **Regression risk:** Medium. This is trust code. The two provider flag values (0x80 and 0x1000) must stay as they are for each caller.
- **Validation:** Compared both declarations field by field: same order, sizes and GUID. Strongest argument against: NetworkSetupPackage.cs is compiled into the AOT setup helpers and should stay self-contained. SetupHelper.props already links five other MonCore.Windows source files, so one more is a one-line change. The publisher check and the flags stay with each caller.

#### A4-MW-3 · P2 · The event reader has two copies of its bounded read loop, and a hand-written copy of its query builder

- **Location:** `src/MonCore.Windows/Monitoring/WindowsHistoryEventReader.cs:148`, `:204`, `:181`, `:273`
- **Description:** ReadBounded and ReadCore each enumerate events up to a cap, set LimitReached and Unknown at the cap, and map TimeoutException and four other exception types to a coverage status. ReadBounded repeats the same exception mapping for the oldest-event read. BuildCrashQuery formats the time range and writes the Application selectors by hand, although the private BuildQuery overload already takes any selector list.
- **Why it is unnecessary:** The two loops differ only in the cap and in the final reversal. The exception-to-status mapping appears three times in one file, so a newly handled exception type must be added three times. The reliability feature added a third selector list through BuildQuery and left the crash query on the older path.
- **Recommendation:** Add one private helper that reads into a list up to a cap and returns the status and limit flag, and one that maps an exception to a status. Call them from ReadBounded and ReadCore. Replace BuildCrashQuery's body with a call to the BuildQuery overload with a new two-entry CrashSelectors list.
- **Benefit:** About 40 fewer lines, one cap rule and one exception mapping.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. WindowsHistoryEventReaderTests covers the cap, overflow, timeout and failure cases for both paths.
- **Validation:** Compared both loops statement by statement. Strongest argument against: the crash query is one Select with an 'or', while BuildQuery writes one Select per provider. Selects in one Query are combined, and Read and ReadReliability already depend on that. The test that pins the single-Select text (WindowsHistoryEventReaderTests, BuildCrashQuery_SelectsOnlyApplicationErrorsAndHangsWithinTheRequestedRange) needs its last assertion changed.

#### A4-MW-4 · P3 · Two result records hold the same four fields, and one read converts there and back

- **Location:** `src/MonCore.Windows/Monitoring/ReliabilityEventResult.cs:6`; `src/MonCore.Windows/Monitoring/CrashEventResult.cs:10`; `src/MonCore.Windows/Monitoring/WindowsHistoryEventReader.cs:137`, `:69`
- **Description:** WindowsLogEventResult was added for the Reliability view with the same fields as CrashEventResult: events, coverage, limit flag and oldest event. ReadBounded returns the new record, ReadCrashesCore copies it into the old one, and ReadReliability copies that back into the new one.
- **Why it is unnecessary:** The coverage value already names its log, so the 'Application' in the old property names adds nothing. Two types for one shape mean two conversions, and every consumer has to know which it was given.
- **Recommendation:** Return WindowsLogEventResult from ReadCrashes and delete CrashEventResult and both conversions. Rename the two properties at the call sites in WinMon, WinMon.Cli and WinMon.Mcp.
- **Benefit:** One fewer public type and file, two fewer conversions, about 15 fewer lines.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The compiler finds every use. No serialized shape changes.
- **Validation:** Searched src, tests and tools for CrashEventResult and OldestRetainedApplicationEvent. Strongest argument against: CLI and MCP JSON expose oldestRetainedApplicationEvent. Both build their own report records (CrashCommand.cs:44, CrashTools.cs:58), so their output does not change. MonCore.Windows is not one of the packages shared with other repositories.

#### A4-MW-5 · P3 · Every frame asks Windows for physical memory twice

- **Location:** `src/MonCore.Windows/Monitoring/WindowsResourceSampler.cs:101`, `:109`, `:475`; `src/MonCore.Windows/Monitoring/WindowsHardwareProbe.cs:157`
- **Description:** Sample calls GlobalMemoryStatusEx for total and used memory, then GetPerformanceInfo for available memory and the commit, cache and pool sizes. GetPerformanceInfo also returns total and available physical pages. The struct and import for the first call are a copy of those in WindowsHardwareProbe.
- **Why it is unnecessary:** The sampler already declares PhysicalTotalPages and never reads it. Because the two calls run at different moments, UsedMemoryBytes and AvailableMemoryBytes in one frame need not add up to TotalMemoryBytes.
- **Recommendation:** Set TotalMemoryBytes and UsedMemoryBytes from PhysicalTotalPages and PhysicalAvailablePages, keeping the available <= total check. Delete the GlobalMemoryStatusEx call, struct and import from the sampler.
- **Benefit:** About 24 fewer lines, one fewer native call and one fewer record copy per one-second sample, and memory figures from a single moment.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Same source values. Total and used memory would now also be missing if GetPerformanceInfo failed.
- **Validation:** Called both functions three times on this machine. The totals were identical (134,813,700,096 bytes) and available memory was identical in two of three runs and one 4 KB page apart in the third. Strongest argument against: a separate call keeps total and used memory if GetPerformanceInfo fails. Every other memory total already depends on that call. docs/design/HOVER-DETAILS.md:30 says the second call was added next to the existing one, but it does not ask for a fallback; that line would need an update.

#### A4-MW-6 · P3 · The GPU sampler repeats its collection pass and branches on a test seam at five sites

- **Location:** `src/MonCore.Windows/Monitoring/WindowsGpuSampler.cs:231`, `:99`, `:500`, `:512`, `:548`, `:266`
- **Description:** Sample and ReadStressMetrics both collect, check the interval, choose between the native reader and an injected one, parse, and swap the instance dictionaries. Inside ReadCounters, three more sites choose between the PDH import and an injected delegate that has the same signature. Aggregate and AggregateProcesses are public but only tests call them.
- **Why it is unnecessary:** _readStressCounters is named for the stress test but also feeds Sample. MemoryPressureCounter solves the same problem by passing PdhNative.PdhGetFormattedCounterArrayW as the default delegate, so the conditionals are not needed. A search of src, tests and tools finds Aggregate and AggregateProcesses only in GpuSamplingTests.
- **Recommendation:** Add one private method that collects and returns the parsed readings, or null when the interval is not valid, and use it in both callers. Resolve the reader delegate once with 'read ??= PdhNative.PdhGetFormattedCounterArrayW'. Make Aggregate and AggregateProcesses internal, since only tests use them. Rename _readStressCounters.
- **Benefit:** About 25 fewer lines, two fewer public members, and one interval rule instead of two.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. GpuSelectionTests, GpuThermalLifetimeTests and GpuCounterArrayTests cover both callers and the reader.
- **Validation:** Compared both passes. Two differences must be kept or settled on purpose: Sample also records the collection file time, and it requires an interval above zero. Strongest argument against: the conditionals might avoid a delegate allocation each second. The compiler caches a delegate made from a static method group, so there is none after the first call.

#### A4-MW-7 · P3 · Pipe and security-descriptor interop is pasted into three files

- **Location:** `src/MonCore.Windows/Monitoring/NetworkSetupPipe.cs:61`; `src/MonCore.Windows/Monitoring/ProtectedServicePipe.cs:91`, `:40`; `src/MonCore.Windows/Monitoring/ProtectedServiceProcess.cs:40`
- **Description:** NetworkSetupPipe and ProtectedServicePipe each convert an SDDL string, fill SECURITY_ATTRIBUTES, create a named pipe, wrap it in NamedPipeServerStream and free the descriptor. Each has its own struct and three imports. ProtectedServiceProcess has a third copy of the conversion and LocalFree imports.
- **Why it is unnecessary:** Only the SDDL, instance count, buffer sizes, timeout and first-instance flag differ. The copies have drifted: the setup pipe disposes the native handle when creation or wrapping fails, and the service pipe does not.
- **Recommendation:** Add one internal native class with the descriptor conversion and a CreatePipe(name, sddl, openMode, instances, output, input, timeout) method that uses the setup pipe's cleanup. Keep each caller's SDDL and its exception type where they are.
- **Benefit:** About 35 fewer lines, and the same handle cleanup for both pipes.
- **Effort:** S (under 1 hour)
- **Regression risk:** Medium. These pipes are trust boundaries, so the SDDL strings, flags and exception types must not change.
- **Validation:** Compared the flags: 0x40080003 and 0x8 are the same values as the named constants. Strongest argument against: security code should stay readable in one file. The SDDL and authentication stay in their own files; only the native plumbing moves. None of the three files is linked into another project through SetupHelper.props.

#### A4-MW-8 · P3 · Disk media matching counts by hand and returns a pair that the caller joins again

- **Location:** `src/MonCore.Windows/Monitoring/WindowsHardwareInventory.cs:172`, `:188`, `:168`
- **Description:** MatchDiskMedia runs two counting loops, clears the media row when the count is not one, and returns the row with a separate flag that says whether the disk ID was unique. The only caller uses the row only when the flag is true.
- **Why it is unnecessary:** The file already has UniqueDiskMatch for 'exactly one match or null'. The truncation condition is tested in both loops and again by the caller.
- **Recommendation:** Return null early when either list is missing or truncated or the ID or format is absent. Then return disks.Count(same ID) == 1 ? UniqueDiskMatch(media.Where(same ID and format)) : null. Drop the tuple and the disksIncomplete and id parameters.
- **Benefit:** About 14 fewer lines, and one nullable result instead of a pair.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. HardwareDiskCharacterizationTests covers duplicate, missing and truncated rows.
- **Validation:** Walked through missing, blank, duplicate and truncated inputs: each gives a null media type both ways. Strongest argument against: the strict matching protects against wrong disk types. The proposal keeps every condition and only removes the hand counting. This is on-demand code, so speed is not a reason.

#### A4-MW-9 · P3 · Both wire formats hand-write Stream.ReadExactlyAsync

- **Location:** `src/MonCore.Windows/Monitoring/LocalServiceWire.cs:57`; `src/MonCore.Windows/Monitoring/NetworkSetupWire.cs:49`
- **Description:** LocalServiceWire and NetworkSetupWire each loop over ReadAsync until the buffer is full and throw EndOfStreamException when the pipe closes.
- **Why it is unnecessary:** .NET has had Stream.ReadExactlyAsync(Memory<byte>, CancellationToken) since .NET 7, with the same loop and the same exception type. This project already uses the synchronous ReadExactly in NetworkSetupPackage.
- **Recommendation:** Call stream.ReadExactlyAsync(buffer, token) at the four call sites and delete both helpers.
- **Benefit:** About 18 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Same bytes read and same exception type.
- **Validation:** Strongest argument against: the custom exception text would be lost. ProtectedPipeListener catches EndOfStreamException by type, and the diagnostic log records exception types but not messages.

#### A4-MW-10 · P3 · The setup package keeps network-only overloads that production never calls

- **Location:** `src/MonCore.Windows/Monitoring/NetworkSetupPackage.cs:70`, `:30`, `:82`; `src/MonCore.Windows/Monitoring/ProtectedServiceEndpoint.cs:44`
- **Description:** Open has two overloads and VerifyManifest has four. The shorter ones fill in the network package descriptor. The descriptor also carries the public key resource name, and all three packages set it to the same string.
- **Why it is unnecessary:** A search of src, tests, tools and packaging finds no caller of the three-argument VerifyManifest. The two-argument Open and the overload that takes a key without a descriptor are called only from NetworkSetupPackageTests. The three production callers all pass a descriptor. The key name never varies.
- **Recommendation:** Delete the three overloads and pass ProtectedServiceEndpoints.NetworkPackage from the tests. Replace PublicKeyResourceName with one constant in NetworkSetupPackage.
- **Benefit:** About 18 fewer lines, and no default that could quietly check a package against the network descriptor.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The verification steps do not change; only test call sites do.
- **Validation:** Checked each call's arguments in NetworkSetupPackageTests. Strongest argument against: a key name per package would allow separate keys later. No package does this, and SensorServiceSetupDescriptorTests asserts that the sensor package uses the existing release trust root.

**Considered and rejected**

- The frame source threads a 'timed' flag through every stage: docs/design/PERFORMANCE-LOG.md requires a check of the active session before reading extra clocks, and only a cheap enabled check when idle. Always measuring would break that rule. ReadServiceCatalog and ReadConnections could still share one helper, but the saving is about 15 lines.
- IHardwareProbe and NativeProbe only forward: Two test suites use fakes for this seam to cover truncation and provider failure. The forwarders are 30 lines.
- Thermal zones could use the GPU counter-array reader: The contracts differ. Zones return an empty list on any failure with a 1 MB and 4,096-row cap; the GPU reader retries and throws. ThermalCounterArrayTests pins the zone behaviour.
- InstallationOwner always equals PipeName: It is an ownership marker for installed files, checked by the setup helper. Tying it to the pipe name would break if the pipe version changed.
- Secure XmlReaderSettings in the startup readers look like defaults: XDocument.Load without its own reader allows DTD processing, so the explicit reader is needed for untrusted manifests and task XML.
- Late-bound COM in WindowsStartupTasks: It is on demand, small, and shorter than typed interop or a new package.
- ReadApprovalState lists all value names before reading one: On-demand only, and the saving is about one line.
- Test-named signature hooks in WindowsProcessDetailsReader: The catalog hook tests a path that is hard to force through the public API. Removing the other saves four lines.
- D3DKMT imports in both WindowsGpuDevice and WindowsGpuThermals: About ten shared lines with different handle lifetimes and a test seam on one side.
- BackgroundAppTraffic merge code: Files from several accounts must be merged, and the single-file fast path is documented by its use. No second implementation of the merge was found.
- Hang detection, packaged startup, service startup type: Read in full. Each is direct code with one purpose and no spare layers.

### MonCore.Headless

Runs a monitoring session without a UI for the CLI, MCP server and other hosts. HeadlessRuntime wraps MonitorSession; provider interfaces let each platform supply optional data.

**Target:** net10.0  
**Dependencies:** MonCore.

No supported finding.

**Considered and rejected**

- StartAsync and the HeadlessCapture overload do little: They are public compatibility members of a shipped package. The provider contracts were already handled in MH-1.

### MonCore.Terminal

Shared terminal tables, text cleaning and key navigation. Small static helpers over Spectre.Console and System.CommandLine.

**Target:** net10.0  
**Dependencies:** MonCore, Spectre.Console 0.57.2, System.CommandLine 2.0.15.

No supported finding.

**Considered and rejected**

- TerminalNavigation repeats a short index search: Merging it would save only a few lines.

### MonCore.Mcp

Shared MCP models and tools for portable observations. Projects headless observations into MCP result records.

**Target:** net10.0  
**Dependencies:** MonCore.Headless, ModelContextProtocol 2.4.0.

No supported finding.

### WinMon

The WPF desktop resource monitor: live views, Ask AI, alerts, Flight Recorder, benchmarks, settings and in-app updates. MainWindow is a partial class that connects MonitorSession to UserControl views. Each view takes one Update call per sample and raises events. Preferences are saved as one normalized record. Smoke-test diagnostics are part of the app.

**Target:** net10.0-windows (net10.0-windows10.0.17763.0 for Store builds)  
**Dependencies:** MonCore, MonCore.Ai, MonCore.Windows, System.ServiceProcess.ServiceController 10.0.15, Microsoft.Diagnostics.Tracing.TraceEvent 3.2.8 (not in Store builds)

#### A4-WA-1 · P2 · The table row style and template are copied into five views, and the focus outline has drifted

- **Location:** `src/WinMon/Controls/ServicesView.xaml:199`, `:213`; `src/WinMon/Controls/StartupAppsView.xaml:74`; `src/WinMon/Controls/UsageView.xaml:346`; `src/WinMon/Controls/ConnectionsView.xaml:329`; `src/WinMon/Controls/BackgroundTrafficView.xaml:148`
- **Description:** Services, Startup apps, Usage, Connections and Background traffic each declare an inline ListBoxItem style of 27 to 39 lines. Every copy has the same setters, the same Selection border and the same selected trigger. Connections and Background traffic draw keyboard focus with a separate overlay border. The other three change the Selection border from 0,0,0,1 to 1.
- **Why it is unnecessary:** All five views already merge ActivityTableResources.xaml, which exists to share table markup and holds the shared ListBox template. The copies already behave differently: in Services, Startup apps and Usage the focused row's content moves by one pixel, because its border gains a left, top and right edge. The overlay version avoids this. BackgroundTrafficView (f44c3dec) added a fifth copy.
- **Recommendation:** Add one keyed ListBoxItem style, using the FocusOutline version, to ActivityTableResources.xaml. Use it directly in Services. The other four use a small BasedOn style that sets only AutomationProperties.Name and, where needed, HelpText.
- **Benefit:** The five blocks total 164 lines. One shared style of about 35 lines plus short BasedOn styles removes about 105 lines and gives all tables the same focus outline.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Markup only. The selected look is the same in all five copies.
- **Validation:** Compared the five blocks line by line. No test, tool or C# file looks up Selection or FocusOutline by name. The strongest objection is that the accessibility bindings differ per view, but BasedOn handles that with one or two setters. FlightRecorderWindow.xaml has a similar style for ListViewItem with a GridViewRowPresenter; that is a different control and is left out.

#### A4-WA-2 · P2 · The suspend, affinity and efficiency menu items are built by two copies of the same code

- **Location:** `src/WinMon/Controls/ProcessRow.cs:388`, `:418`; `src/WinMon/Controls/ProcessActionBar.cs:287`, `:317`
- **Description:** The row context menu and the action bar's More menu each build the Suspend/Resume, Set affinity and Efficiency mode items. The eligibility rules, tooltips, check state and labels are the same expressions in both files. Each class also stores its own copies of the five eligibility delegates.
- **Why it is unnecessary:** Priority, end-tree, pop-out and icon items are already shared through ProcessPriorityMenu.Create, ProcessRow.EndTreeItem, AddPopOutMenuItem and ActionItem. The control items are the remaining copy. A safety rule here, such as not offering Suspend for a process that something else suspended, has to be changed twice.
- **Recommendation:** Add a ProcessControlMenu.Add(menu, snapshot, enabled, owned, observed, canSuspend, readEfficiency, request) helper beside ProcessPriorityMenu and call it from both places. The action bar keeps its own ObserveSuspension call.
- **Benefit:** The two blocks are about 45 lines each. Sharing them removes about 40 lines and leaves one copy of the eligibility rules.
- **Effort:** M (1–4 hours)
- **Regression risk:** Medium. These items control running processes. Existing characterization tests cover both menus.
- **Validation:** Compared both bodies. They differ only in how the enabled flag is composed, how the action is raised, and the observation call, and all three can be passed in. ProcessMenuCharacterizationTests and ProcessActionMenuCharacterizationTests cover both menus, including the delegate call order, so the helper must keep that order. The wider menus differ in item order and are deliberately not included.

#### A4-WA-3 · P2 · The process and service Properties windows are near copies

- **Location:** `src/WinMon/Controls/ServicePropertiesWindow.cs:32`, `:64`; `src/WinMon/Controls/ProcessPropertiesWindow.cs:38`, `:72`
- **Description:** Both windows build the same layout in code: size, theme, heading, footer with an optional pop-out button, Copy and Close buttons, and a read-only text box. ServicePropertiesWindow is also the generic text window, used for connections and usage.
- **Why it is unnecessary:** The process version adds only a delayed inspection read that replaces the text and enables Copy. The other 60 or so lines match, including margins, font sizes and button widths.
- **Recommendation:** Let ProcessPropertiesWindow derive from ServicePropertiesWindow, or give one TextPropertiesWindow an optional Func<Task<string>> that loads the final text. Expose the details box and Copy button as protected or internal members.
- **Benefit:** Removes about 55 of the 105 lines in ProcessPropertiesWindow.cs.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Fixed layout with only two small differences.
- **Validation:** Read both files in full. The strongest objection is that the process window has a lifecycle, IsClosed and the asynchronous read. That is about 20 lines and does not touch the shared layout. Tests construct ProcessPropertiesWindow, so its name and constructor should stay. Its accessible name for the text also differs and needs a parameter.

#### A4-WA-4 · P2 · Network quality is turned into a message by four copies that disagree on order

- **Location:** `src/WinMon/Controls/ConnectionsView.xaml.cs:664`, `:934`; `src/WinMon/Controls/CaptureReportText.cs:230`, `:536`
- **Description:** NetworkStateText checks WarmingUp before Incomplete. NetworkDetails in the same file, and AppendConnectionNetworkStatus in capture reports, check Incomplete first. The network leaders section of a capture report prints both lines.
- **Why it is unnecessary:** The flags can be set together: NetworkTrafficLedger adds WarmingUp whenever rates are unavailable and CapacityExceeded separately. In that state the Connections notice says monitoring is warming up while the details for a selected row say it is incomplete. The Incomplete, Discontinuity and CapacityExceeded test is also written out again in RowHistoryText and PopOutMonitorData.
- **Recommendation:** Add one ConnectionsView.NetworkQualityText(quality), or a small static class, that returns the message with one agreed order. Call it from all four places. Keep the Provisional message as an optional last case, because reports omit it.
- **Benefit:** Removes about 20 lines of repeated flag tests and makes the notice, the details and the reports agree.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The only visible change is which message wins when two flags are set.
- **Validation:** Read all four mappings and the code that sets the flags in src/WinMon.NetworkService/NetworkTrafficLedger.cs. The strongest objection is that the report deliberately prints both messages in the leaders section. No comment or test name says so, and the same report's connections section prints only one.

#### A4-WA-5 · P2 · Settings has three copies of the service busy state, and Ctrl+Tab checks only one

- **Location:** `src/WinMon/Preferences/SettingsWindow.cs:1824`, `:1986`, `:2119`, `:1648`; `src/WinMon/Preferences/SettingsWindow.BackgroundCollection.cs:185`, `:213`
- **Description:** The network, sensor and background collection changes each lock Save, the page and the sidebar with their own code. All three disable the sidebar. HandleSectionKeyDown then blocks Ctrl+Tab only while the network service changes.
- **Why it is unnecessary:** Three copies of one window lock must be kept in step, and they are not. From the code, Ctrl+Tab still changes the section during a sensor or background collection change, although the sidebar is disabled. The combined ServiceSaveInProgress property already exists but this handler does not use it.
- **Recommendation:** Add one method that enables or disables Save, the page and the sidebar, and call it from all three paths. Keep each service's own controls and status text where they are. Use ServiceSaveInProgress in HandleSectionKeyDown.
- **Benefit:** One lock for the window, about 15 fewer lines, and the same keyboard behaviour for all three services.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. SettingsNavigationCharacterizationTests binds SetNetworkMonitoringBusy by name, so keep that method. The key handler is a measured path, so keep the busy check a simple field test.
- **Validation:** Read all three paths and the key handler. Searched the tests: only the network busy state is covered for Ctrl+Tab. The behaviour was not reproduced in a running window. This is what remains after WA-13, which shared only the try/catch.

#### A4-WA-6 · P2 · The Dark and Light capture loop is written out 34 times in the smoke diagnostics

- **Location:** `src/WinMon/Diagnostics/WindowDiagnostics.CompactScenarios.cs:251`, `:233`; `src/WinMon/Diagnostics/WindowDiagnostics.Gauges.cs:387`, `:471`; `src/WinMon/Diagnostics/WindowDiagnostics.FeatureScenarios.cs:242`
- **Description:** The same loop appears 34 times in 11 files. In 31 of them, ApplyTheme follows within five lines, and most then redraw and save a PNG named after the theme. The temperature scenario is also written twice, once for the full view and once for the compact view, and each copy repeats the loop four times.
- **Why it is unnecessary:** Each new captured state costs about nine copied lines. The two temperature scenarios use the same sample builder, thermal reading, state order and restore step. They differ only in a few sample values, the draw call, the file prefix and the extra tooltip captures in the full view.
- **Recommendation:** Add one helper that applies each theme to a window and runs a callback with the lowercase theme name. Move the temperature states into one method that takes the draw action, file prefix and optional extra capture. Leave loops that do something different.
- **Benefit:** Roughly 100 to 150 fewer lines, and one place to change the theme step or the temperature states.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Only diagnostics change. File names must stay the same, because the smoke output is reviewed by name.
- **Validation:** Counted the loops with grep and counted those followed by ApplyTheme with awk. Compared both temperature scenarios line by line.

#### A4-WA-7 · P3 · The three temperature peak searches are one loop written three times

- **Location:** `src/WinMon/MainWindow.Temperature.cs:38`, `:53`, `:69`; `src/WinMon/MainWindow.Details.cs:239`, `:390`
- **Description:** ThermalZonePeak, GpuThermalPeak and CpuTemperaturePeak each walk the history from newest to oldest, stop at a gap or after 10 minutes, and keep the hottest sample. Only the value they read differs. The text for a peak is also built three times in MainWindow.Details.cs.
- **Why it is unnecessary:** The three bodies have the same window check, gap check and comparison. IReadOnlyList.Reverse() is the LINQ version, which copies the whole history list before the walk starts. The CPU details run it twice for the CPU peak (once for the text, once for the row visibility) and once more for every ACPI thermal zone. This repeats on each update while the CPU tooltip is open. MainWindow.CaptureIncidents.cs already has NewestFirst, which walks a list backwards without a copy.
- **Recommendation:** Write one TemperaturePeakOver(latest, Func<ResourceSample, double?> read) that uses NewestFirst, and one method that formats a peak. Compute the CPU peak once and use it for both the text and the visibility.
- **Benefit:** About 30 lines fewer. With two thermal zones, an open CPU tooltip goes from 4 list copies per update to none. Each copy is up to 600 references at the default history capacity.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The selector must return null when the CPU sensor identity differs, as the current continue does. Everything else is the same loop.
- **Validation:** Read all three methods, their callers and MonitorHistory.Samples. Strongest argument against: the code only runs while a tooltip is open, so the copies are cheap. That is why this is P3; the repeated loop is still needless.

#### A4-WA-8 · P3 · Eight copies of the Ask AI live-sample lookup, and three skip the failure check

- **Location:** `src/WinMon/Ai/AskAiController.Readings.cs:87`, `:262`, `:334`, `:508`, `:517`
- **Description:** The expression that picks the test override or the latest full sample is written out eight times in one class. Five copies first return null when sampling has failed. The copies in ReadSystemHealth, ReadCurrentReadings and ReadPerformanceAndUsage do not.
- **Why it is unnecessary:** The copies are at lines 87, 262, 268, 286, 297, 334, 508 and 517. Nothing near the three unchecked copies explains the difference. A reader cannot tell whether it is intended.
- **Recommendation:** Add one private method LiveSample() to AiReadings that holds the failure check and the override. Use it in all eight places, or add a second named method if the three unchecked readers are meant to use the last sample.
- **Benefit:** About 10 lines fewer, and one place that decides what counts as the current sample.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Adding the check to the three readers makes them report unavailable at once after a failure, instead of using a sample that can still be up to 3 seconds old. Keep the check out of those three if that matters.
- **Validation:** Searched the Ask AI controller files for LiveSample, LatestFull and ReadingsUnavailable. Strongest argument against: the three readers reject samples older than 3 seconds for resource values, so the missing check is mostly hidden. That does not justify eight copies.

#### A4-WA-9 · P3 · AiDataTool keeps a second stream reader that only tests use

- **Location:** `src/WinMon/Ai/AiDataTool.cs:177`, `:179`, `:405`, `:407`, `:409`; `src/WinMon/Ai/AiClient.cs:80`
- **Description:** Stream parsing moved to MonCore.Ai. AiDataTool still owns an AiToolCallReader and forwards ObserveCompletion, ObserveClaude and Complete to it. It also keeps RequestBody, which wraps Request(...).Body(...).
- **Why it is unnecessary:** AiClient.ChatAsync is the only production user. It calls AiDataTool.Request and tool.Read(calls), because AiProviderClient has its own reader. A search of src, tests and tools finds the Observe methods only in tests (33 calls) and RequestBody only in tests (3 calls).
- **Recommendation:** Move the four members and the reader into a small helper in tests/WinMon.Tests that feeds an AiToolCallReader and passes its calls to AiDataTool.Read. Point the tests at it.
- **Benefit:** About 10 production lines fewer. Each chat request stops creating an unused reader and its two SortedDictionary objects.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Production behaviour does not change. The work is a mechanical edit of the test call sites.
- **Validation:** Checked every caller by search. Strongest argument against: SHARED-ASK-AI.md wants tests to go through the WinMon adapter. They still would, because the helper ends in AiDataTool.Read.

#### A4-WA-10 · P3 · JSON attributes on AiMessage have no effect

- **Location:** `src/WinMon/Ai/AiClient.cs:10`, `:11`, `:13`; `src/WinMon/Ai/AiDataTool.cs:208`
- **Description:** AiMessage has two JsonPropertyName attributes and a JsonIgnore attribute on each of its other properties. AiMessage is not serialized any more.
- **Why it is unnecessary:** AiDataTool.Request copies each message to an AiChatMessage, which MonCore.Ai formats for the provider. Saved chats use AiSavedMessage. A search for Serialize in src/WinMon and MonCore.Ai, and for AiMessage near JSON calls in tests, finds nothing that writes an AiMessage.
- **Recommendation:** Delete the attributes and the unused using.
- **Benefit:** About 18 lines fewer, and the type no longer looks like a wire format.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The properties are internal, so System.Text.Json would skip them even if someone serialized the record later.
- **Validation:** Strongest argument against: the attributes guard against sending readings by mistake. They do not, because the default serializer already ignores internal properties.

#### A4-WA-11 · P3 · A hidden ProcessRow is built for each window and never shown

- **Location:** `src/WinMon/MainWindow.xaml.cs:41`, `:1215`
- **Description:** MainWindow creates a full ProcessRow control in the _otherRow field. The only other use is an InvalidateVisual call when the theme changes.
- **Why it is unnecessary:** A search of src, tests and tools finds just these two lines. The control is never added to a panel, so it can never be drawn.
- **Recommendation:** Delete the field and the InvalidateVisual call.
- **Benefit:** 2 lines, and one ProcessRow control with its child elements and event handlers fewer at each window start.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The control is not in the visual tree and nothing reads it.
- **Validation:** Searched for the name in all source folders. Strongest argument against: the constructor could have a needed side effect. The part read sets only instance properties and handlers.

#### A4-WA-12 · P3 · AiHistorySkill repeats its metric list and its result ending

- **Location:** `src/WinMon/Ai/AiHistorySkill.cs:65`, `:121`, `:483`; `src/WinMon/Ai/AiDataTool.cs:592`
- **Description:** CaptureAsync lists 17 metrics over six lines to choose the single-metric path. The list means every history metric except Cpu, Memory, Io and SecondaryIo. CaptureLastDayAsync also repeats the body of the local FormatContext function: publish the chart, publish the lead, choose the title, join the text.
- **Why it is unnecessary:** A new metric must be added to the list by hand, and a forgotten one silently falls into the general overview. ReadHistoryMetric already rejects the four metrics that have no history, so the short form covers the same requests from a model.
- **Recommendation:** Test for the four overview metrics and return early for all others. Move FormatContext to a private static method that takes the heading, and call it from both places.
- **Benefit:** About 9 lines fewer, and one less list to update for each new metric.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. A direct call with NetworkRate, NetworkTotal, Threads or Handles would take the other path. Confirm that question routing never sends those to History.
- **Validation:** Compared the list with the AiSkillMetric enum and with ReadHistoryMetric. Strongest argument against: an explicit list is safer. Here it is the opposite, because the fallback gives a wrong-shaped answer without an error.

#### A4-WA-13 · P3 · Ask AI readers repeat the process match and process name rules

- **Location:** `src/WinMon/Ai/AiLiveProcessDetails.cs:79`; `src/WinMon/Ai/AiSkillData.cs:201`, `:49`; `src/WinMon/Ai/AiHistorySkill.cs:582`; `src/WinMon/Ai/AiNetworkTraffic.cs:60`, `:111`; `src/WinMon/Ai/AiSlowdown.cs:144`, `:172`; `src/WinMon/Ai/AiSlowdownTraffic.cs:97`
- **Description:** AiLiveProcessDetails.ReadApplication removes a .exe ending, calls ProcessSearch.Filter and drops process ID 0. AiSkillData.MatchProcesses does exactly the same. The rule that shows the app name, or the process name when there is none, is also written out in five Ask AI files.
- **Why it is unnecessary:** AiAppPorts, AiProcessSignatures and AskAiController.Readings already use MatchProcesses. The three-step copy in AiLiveProcessDetails is the only one left.
- **Recommendation:** Call MatchProcesses in ReadApplication and keep its sort. Add AiSkillData.ProcessName(ProcessUsage) and use it for the name rule.
- **Benefit:** About 3 lines fewer, and 7 copies of the name rule become one call.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The expressions are equivalent. MatchProcesses returns no rows for a blank name, where the copy would match every process.
- **Validation:** Compared both bodies line by line and searched for the name rule. Strongest argument against: ConnectionQuery.DisplayName exists already. It treats a blank name differently, so a local helper is the safer step.

#### A4-WA-14 · P3 · Two parsers read the same clock time from a history question

- **Location:** `src/WinMon/Ai/AiDataIntent.cs:427`, `:622`; `src/WinMon/Ai/AiQuestionRange.cs:22`, `:336`
- **Description:** AiDataIntent.TryHistoryQuestion and AiQuestionRange.ResolveHistory both find a clock time and convert a.m. or p.m. to 24 hours. Each has its own regex and its own conversion.
- **Why it is unnecessary:** The HistoryClock and Clock patterns are identical, and so are the range check and the conversion line. A change to one, such as a new way to write the time, would leave question routing and range resolution in disagreement.
- **Recommendation:** Add one AiQuestionRange method that turns a Clock match into HH:mm text, or null. Use it in both places and delete HistoryClock.
- **Benefit:** About 10 lines and one generated regex fewer.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Both callers keep their own rule for how many times a question may contain.
- **Validation:** Compared the two patterns character by character. Strongest argument against: the callers differ, since one accepts the first match and the other needs exactly one. Only the shared conversion moves.

#### A4-WA-15 · P3 · The detailed history text checks for a gap 19 times in one method

- **Location:** `src/WinMon/Ai/AiDetailedHistory.cs:52`, `:65`, `:75`
- **Description:** Format writes sample.IsGap ? null : in front of each measured value.
- **Why it is unnecessary:** The condition is the same for the whole method. It appears 19 times and hides which values are printed. A new value without the check would show a reading for a gap.
- **Recommendation:** Choose the source once: for a gap, use a new ResourceSample that copies only the device names and IDs, and a null CPU total. Then print the values directly.
- **Benefit:** 18 repeated conditions removed and about 6 lines fewer.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The output must keep the device names for a gap. A test with a gap sample that still holds resource values would cover it.
- **Validation:** Counted the checks. Strongest argument against: gap samples might already be empty, so the checks could just go. RecentResourceHistory marks a sample as a gap without clearing its resources, so one check must stay.

#### A4-WA-16 · P3 · Selection and remainder updates still re-apply unchanged resource references

- **Location:** `src/WinMon/Controls/ProcessRow.cs:748`; `src/WinMon/Controls/ServicesView.xaml.cs:568`; `src/WinMon/Controls/ProcessActionBar.cs:355`, `:185`; `src/WinMon/Controls/UsageView.xaml.cs:440`
- **Description:** Each refresh of the Processes view sets two references on the remainder row, one on the action bar accent, and creates a new unfrozen red brush for the End button. Each Services refresh sets four references. Each Usage refresh sets one.
- **Why it is unnecessary:** ProcessRow already has SetResourceKey, whose comment says a new reference is re-resolved through the element tree and should be set only when the key changes. The previous audit fixed this pattern (WA-8, commit 28bf381e) in MetricReadout and MainWindow only, so these places were missed.
- **Recommendation:** Set the two remainder references once, since that row always shows them muted. Make SetResourceKey internal and use it for the accent and status brushes. Make the End button brush a frozen static field.
- **Benefit:** Removes three resource lookups, one array and one brush per Processes refresh, and four lookups per Services refresh.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The same keys are applied, only less often.
- **Validation:** Traced the callers: ServicesView.RefreshRows and UsageView.RefreshRows call their button updates every time, and ProcessesView calls ProcessActions.Update from its refresh. The strongest objection is that the cost is small. The code base already treats this as worth avoiding in the same class, and the fix is a few lines.

#### A4-WA-17 · P3 · UsageText.Bytes creates a five-item array on every call

- **Location:** `src/WinMon/Controls/UsageText.Bytes.cs:10`
- **Description:** Every call allocates a new string array of unit names and then reads one entry.
- **Why it is unnecessary:** TableMetricText.IoRate calls it for every process row with an I/O reading on each refresh. Connection rows call it for received and sent totals. The array never changes.
- **Recommendation:** Declare it as ReadOnlySpan<string> units = [...], or make it a static readonly field.
- **Benefit:** Removes one 64-byte array per formatted value, such as 20 per refresh with 20 process rows showing I/O.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. One-line change with the same output.
- **Validation:** Followed the callers through TableMetricText.IoRate, ProcessRow and ConnectionDisplayRow. A collection expression assigned to string[] always creates an array. The strongest objection is that the formatted string is allocated anyway, but this one is simply avoidable.

#### A4-WA-18 · P3 · ProcessActionBar kept its own copies of the shared action-bar helpers

- **Location:** `src/WinMon/Controls/ProcessActionBar.cs:141`, `:345`, `:234`, `:339`
- **Description:** ArrangeButtons repeats ActionBarMenu.Arrange, OpenMore repeats ActionBarMenu.Open, and CreateMoreMenu repeats ActionBarMenu.Create. ObserveSuspension also rebuilds the status text that StatusText already returns.
- **Why it is unnecessary:** The previous audit moved this code from four views into ActionBarMenu (WA-5), but this class was not converted. The recorded reason for leaving part of WA-5 concerns menu routing in Services and Usage, not this class.
- **Recommendation:** Call ActionBarMenu.Create, Open and Arrange with a summary width of 300. In ObserveSuspension, set _status.Text = StatusText(snapshot, snapshot.Process) after storing the observed state.
- **Benefit:** Removes about 18 lines. Arrange also skips the layout assignments when nothing changed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The helpers do the same work with the same values.
- **Validation:** Compared each method with its ActionBarMenu version. The arrange formula differs only in the summary width, which is already a parameter. StatusText checks the stored identity and state, which ObserveSuspension sets just before.

#### A4-WA-19 · P3 · Opening a file or folder in Explorer is written four times

- **Location:** `src/WinMon/Controls/ProcessesView.xaml.cs:1128`; `src/WinMon/Controls/UsageView.xaml.cs:555`; `src/WinMon/MainWindow.Captures.cs:431`; `src/WinMon/Preferences/AutoCaptureSection.cs:430`
- **Description:** Processes and Usage have the same method that checks the file, starts explorer.exe with /select and shows a notice on failure. The capture menu and Automatic captures settings have the same method for a folder.
- **Why it is unnecessary:** The Windows folder path, start settings, four caught exception types and notice are repeated in each copy.
- **Recommendation:** Add a static ExplorerLauncher with ShowFile(window, path) and OpenFolder(window, path, title), and call it from the four places.
- **Benefit:** Removes about 35 lines and keeps the full explorer.exe path, a safety detail, in one place.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The bodies are the same apart from the argument and notice title.
- **Validation:** Searched src for explorer.exe and found exactly these four users. The strongest objection is that the owner window differs, which one parameter covers.

#### A4-WA-20 · P3 · Column heading ranking code is copied in three views

- **Location:** `src/WinMon/Controls/ServicesView.xaml.cs:299`; `src/WinMon/Controls/UsageView.xaml.cs:293`; `src/WinMon/Controls/ProcessesView.xaml.cs:652`
- **Description:** Processes, Services and Usage each mark the sorted heading with an arrow, a semibold weight and a foreground key, using the Tag property to skip unchanged headings. Each constructor also adds the same underline-on-hover handlers.
- **Why it is unnecessary:** The loop body and the hover handlers are the same in all three. Only the list of headings and the tooltips differ.
- **Recommendation:** Add static helpers RankHeader.Mark(header, label, active) and RankHeader.UnderlineOnHover(header), and keep the per-view lists.
- **Benefit:** Removes about 20 lines and keeps the Tag shortcut in one place.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Moves identical statements.
- **Validation:** Compared the three methods and constructors. The strongest objection is that the lists differ, but the helper takes one heading at a time.

#### A4-WA-21 · P3 · CpuGraph maps metrics to brush keys in four places

- **Location:** `src/WinMon/Controls/CpuGraph.cs:337`, `:842`, `:851`, `:862`; `src/WinMon/Controls/CpuGraph.TopProcesses.cs:17`
- **Description:** MetricBrush maps a metric number to its chart brush. The overlay branch of OnRender builds a local array with the same six keys on every render. Two more switches map metrics to text keys and text keys to chart keys. Top processes adds an array that maps each index to itself.
- **Why it is unnecessary:** The local array repeats MetricBrush entry for entry, and TopProcessMetrics[slot] always equals slot.
- **Recommendation:** In the overlay loops call MetricBrush(metric, accent) for metrics 0 to 5. Delete the local array and TopProcessMetrics, and pass the slot directly. MetricBrush can use ChartBrushKey(MetricBrushKey(metric)).
- **Benefit:** Removes about 12 lines and one array per overlay render.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The keys are the same in the same order.
- **Validation:** Compared the six entries of each mapping. TopProcessMetrics has three uses, all indexed by a slot below five. The strongest objection is that the array documents colour reuse, but its comment can stay beside TopProcessCount.

#### A4-WA-22 · P3 · CpuGraph repeats its hover tooltip and processor lookup

- **Location:** `src/WinMon/Controls/CpuGraph.cs:1164`, `:1173`, `:1053`
- **Description:** Two methods loop over the processor cells to find the one under the pointer. One returns its index and the other its rectangle. OnMouseMove and RefreshLanguage each choose the same tooltip text from sample and processor.
- **Why it is unnecessary:** Both lookups run for one mouse move over the logical processor chart, so the cells are walked twice.
- **Recommendation:** Return (int Index, Rect Graph)? from one lookup method. Move the tooltip choice into one HoverText(point) method used by both callers.
- **Benefit:** Removes about 18 lines and one cell walk per mouse move on that chart.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The same geometry and text are used.
- **Validation:** Read both lookups and both tooltip blocks. RefreshLanguage also clears the tooltip when the pointer is outside or a sample is selected, and that check stays in the caller.

#### A4-WA-23 · P3 · The process display name rule is copied in three Controls files

- **Location:** `src/WinMon/Controls/ProcessRow.cs:583`; `src/WinMon/Controls/CpuGraph.TopProcesses.cs:104`; `src/WinMon/Controls/SnapshotText.cs:108`
- **Description:** Each place picks the app name, then the product name, then the process name. SnapshotText also adds the member count, exactly as ProcessRow.PopOutName does.
- **Why it is unnecessary:** A copied snapshot, the Top processes chart and the process row must show the same name, but nothing ties them together.
- **Recommendation:** Make ProcessRow.DisplayName internal and call it from CpuGraph. Call ProcessRow.PopOutName from SnapshotText.
- **Benefit:** Removes about 9 lines and keeps the three displays in step.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The expressions are the same.
- **Validation:** Compared the three expressions and NameWithMembers. CaptureReportText.DisplayName skips the product name, so changing it would change reports; it is left out.

#### A4-WA-24 · P3 · ProcessesView calculates the remainder row in two places

- **Location:** `src/WinMon/Controls/ProcessesView.xaml.cs:435`, `:495`
- **Description:** UpdateRemainderRow and CreateSnapshotReport both work out the hidden process count, including compacted processes, the CPU sum and the I/O sum.
- **Why it is unnecessary:** The two expressions are the same. While a past sample is selected, both run in the same refresh over the same array. The compacted-process rule must be kept the same in both.
- **Recommendation:** Build one SnapshotRemainder? first. Pass it to UpdateRemainderRow and into the report.
- **Benefit:** Removes about 10 lines, two parameters and, while a past sample is selected, a repeat of the passes over the hidden processes.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Pure calculation with the same inputs.
- **Validation:** Compared the expressions. They differ only in null handling for the visible sample, which is non-null when the report is made.

#### A4-WA-25 · P3 · A services capture report ranks the whole history once per service

- **Location:** `src/WinMon/Controls/ServicesView.xaml.cs:598`, `:591`
- **Description:** CaptureReport calls FormatDetails for every listed service group. Each call rebuilds the complete service ranking and uses one entry from it.
- **Why it is unnecessary:** ServiceRanking.Build first copies the whole frame history into a new array, then totals the current window for all services. The result is the same for every row in the report.
- **Recommendation:** Give FormatDetails a ServiceRanking parameter. CaptureReport builds it once, and the Properties and Copy handlers build it for their one row.
- **Benefit:** For a report with 100 service groups, one ranking replaces 100.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The input does not change during the report.
- **Validation:** Read ServiceRanking.Build and the caller in MainWindow.Snapshot.cs. The strongest objection is that this runs only when the user copies or saves a snapshot. It runs on the UI thread there, and the fix is one parameter.

#### A4-WA-26 · P3 · ProcessIconProvider and its callers repeat the cache and load code

- **Location:** `src/WinMon/Controls/ProcessIconProvider.cs:29`, `:77`; `src/WinMon/Controls/UsageView.xaml.cs:460`; `src/WinMon/Controls/BackgroundTrafficRow.cs:137`
- **Description:** The process and path icon lookups each have a dictionary, an eviction queue, a 256-entry limit and the same worker-slot wrapper. Usage and Background traffic also repeat the code that sets an icon at once when ready and later when not.
- **Why it is unnecessary:** Only the key type and the load function differ.
- **Recommendation:** Move the cache into a small private generic class with GetOrLoad(key, Func<BitmapSource>). Add a SetWhenReady(path, Action<BitmapSource>) helper to the provider for the two rows.
- **Benefit:** Removes about 25 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The limit, order and worker count stay the same.
- **Validation:** Compared both methods and both callers. The load functions catch slightly different exceptions, and each keeps its own handler. The path-keyed cache itself is needed for apps that have exited.

#### A4-WA-27 · P3 · ResourceTrendGraph draws its lines with two copies of the same loop

- **Location:** `src/WinMon/Controls/ResourceTrendGraph.cs:149`, `:302`
- **Description:** Both methods bin the values, walk the columns, break the figure at gaps and draw the geometry. The mark for a peak is also drawn by the same statement in DrawRangeColumns and DrawBinnedLine.
- **Why it is unnecessary:** The two loops differ only in the pen and in where the peak marks are drawn. A change to gap handling must be made twice.
- **Recommendation:** Extract BuildLine(columns, bounds, maximum), which returns the frozen geometry, and DrawPeaks(columns, ...). Each method then supplies its own pen.
- **Benefit:** Removes about 20 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The drawing calls and order can stay the same.
- **Validation:** Compared both loops line by line. The point, gap and figure logic is identical.

#### A4-WA-28 · P3 · Longer-trend values are formatted by two copies of the same switch

- **Location:** `src/WinMon/Controls/FlightRecorderWindow.xaml.cs:819`; `src/WinMon/Controls/ResourceTrendGraph.cs:384`
- **Description:** The Flight Recorder window and its graph each map a trend metric to a temperature, memory, fan, latency, rate or percentage format.
- **Why it is unnecessary:** The metric lists are the same. The copies differ in two display choices: the percentage has one decimal in the window and none on the axis, and the axis leaves on/off labels blank between 0 and 1.
- **Recommendation:** Keep one static TrendValueText.Format(metric, value, unit, percentFormat). The graph handles its blank on/off labels before calling it.
- **Benefit:** Removes about 18 lines. A new trend metric then needs one format entry instead of two.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Both current formats are kept through the parameter.
- **Validation:** Compared the two methods entry by entry. The strongest objection is the deliberate axis difference, which the fix preserves.

#### A4-WA-29 · P3 · Ask AI repeats the same hide-when-empty style four times

- **Location:** `src/WinMon/Controls/AskAiPanel.xaml:230`, `:242`, `:253`, `:302`
- **Description:** Four text blocks each carry a nine-line inline style that collapses the block when its bound text is null.
- **Why it is unnecessary:** The binding in the trigger always repeats the binding of the Text property. TextBlock turns a null Text into an empty string, so one trigger on Text covers all four.
- **Recommendation:** Add one keyed TextBlock style to the panel resources with <Trigger Property="Text" Value=""> that sets Visibility to Collapsed. Use it on the four blocks.
- **Benefit:** Removes about 30 lines of markup.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. An empty string would now also hide the block, which leaves nothing to show anyway.
- **Validation:** Read the four blocks. The strongest objection is null versus empty text, which TextBlock's own null coercion settles. This was checked by reading, not by running the panel.

#### A4-WA-30 · P3 · Crash exception text is built twice in the Flight Recorder

- **Location:** `src/WinMon/Controls/FlightRecorderWindow.xaml.cs:1304`, `:1447`; `src/WinMon/Controls/FlightRecorderWindow.Reliability.cs:135`
- **Description:** CrashFailure formats the hexadecimal code by hand and appends the exception name in brackets. The Reliability tab builds the same text with CrashGroups.Hex. CrashRow also stores the same summary twice, as Summary and AccessibleName.
- **Why it is unnecessary:** CrashGroups.Hex already returns this exact format, including null for a missing code.
- **Recommendation:** Add one ExceptionText(uint? code) helper in the window and use it in both places. Remove one of the two equal CrashRow fields and bind the other.
- **Benefit:** Removes about 7 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The text is the same.
- **Validation:** Read CrashGroups.Hex: it uses the same prefix, X8 format and invariant culture. The CrashRow constructor passes summary for both fields.

#### A4-WA-31 · P3 · Connections keeps an old combined network column only for tests

- **Location:** `src/WinMon/Controls/ConnectionsView.xaml.cs:1002`, `:100`, `:101`
- **Description:** The combined network column was replaced by Receive and Send columns. NetworkColumnWidth is still set to 172 or 0 on each row and included in its change check. Two aliases still point at the Receive heading.
- **Why it is unnecessary:** No XAML binds NetworkColumnWidth. In production it only decides NetworkVisibility, which network.Enabled already gives. The aliases are used only by ConnectionsViewTests and the benchmark.
- **Recommendation:** Set NetworkVisibility from network.Enabled and delete the property. Delete the aliases, and point the tests and tools/WinMon.Performance/Program.cs at ReceiveHeader and ReceiveHeaderColumn.
- **Benefit:** Removes about 6 production lines and a width that no longer describes any column.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Test and benchmark names change with it, and the compiler finds them all.
- **Validation:** Searched src, tests and tools in .cs and .xaml files for all three names. The strongest objection is that the benchmark uses NetworkHeader, but it can already see internal members.

#### A4-WA-32 · P3 · Seven Ask AI review checks repeat the approve and compare steps

- **Location:** `src/WinMon/Diagnostics/WindowDiagnostics.AskAi.cs:1294`, `:1251`, `:1332`, `:1359`, `:1396`, `:1427`, `:1481`
- **Description:** Each check captures the review, clicks Approve, waits for the request, parses the sent payload and tests that the last message ends with the reviewed text.
- **Why it is unnecessary:** The seven blocks do the same work with different variable names. Only the image name, the preview text and the error message change.
- **Recommendation:** Add one local helper that takes the request, preview, payload index, image name and data name. Keep the scope-specific checks in each scenario, including the extra chat-line check for hardware.
- **Benefit:** About 40 to 50 fewer lines, and a new data scope needs one call.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only a smoke scenario changes, and the same checks still run.
- **Validation:** Read all seven blocks and compared their steps.

#### A4-WA-33 · P3 · Smoke scenarios repeat steps that a shared helper does or could do

- **Location:** `src/WinMon/Diagnostics/WindowDiagnostics.Gauges.cs:312`; `src/WinMon/Diagnostics/WindowDiagnostics.Services.cs:54`; `src/WinMon/Diagnostics/WindowDiagnostics.DesignScenarios.cs:28`, `:602`; `src/WinMon/Diagnostics/WindowDiagnostics.AskAi.cs:1942`; `src/WinMon/Diagnostics/WindowDiagnostics.ConnectionsScenarios.cs:517`, `:526`; `src/WinMon/Diagnostics/WindowDiagnostics.ServicesScenarios.cs:394`
- **Description:** The backdrop capture copies the foreground fallback from CaptureServiceWindowAsync. DesignScenarios writes out the measure and arrange step 12 times beside its own ArrangeDesignSnapshot helper. Four finders each walk the visual tree with their own recursion.
- **Why it is unnecessary:** The first two helpers are in the same partial class and do the same work. The backdrop comment even says it does what the Services smoke does. The four finders differ only in the element they match.
- **Recommendation:** Call CaptureServiceWindowAsync and ArrangeDesignSnapshot. Add one VisualDescendants(root) method and write the four finders as LINQ filters over it. Do not reuse Descendants in ProcessPins.cs, because it walks the logical tree.
- **Benefit:** About 40 to 50 fewer lines and one copy of each step.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only diagnostics change. Three of the finders also test the root element, so the new method must include it or the caller must check it.
- **Validation:** Compared the fallback code, including the content capture call and the note text. Read the four finders and counted the arrange calls with grep.

#### A4-WA-34 · P3 · Two flight recorder checks read private rows through reflection

- **Location:** `src/WinMon/Diagnostics/WindowDiagnostics.FlightRecorder.cs:233`; `src/WinMon/Diagnostics/WindowDiagnostics.FlightRecorderScenarios.cs:141`; `src/WinMon/Controls/FlightRecorderWindow.xaml.cs:1441`, `:1429`
- **Description:** The smoke checks look up the Failure and Name properties by string because the row records are private.
- **Why it is unnecessary:** AGENTS.md says diagnostics use named internal members, so that a rename breaks the build. Here a rename compiles and fails only when the smoke mode runs.
- **Recommendation:** Make the two row records internal, as ReliabilityRow and SavedIncidentRow already are, and cast to them.
- **Benefit:** Shorter checks that the compiler verifies.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only the visibility of two nested records changes.
- **Validation:** Read both checks and the four row records.

#### A4-WA-35 · P3 · The theme to palette lookup dispatches on string length by hand

- **Location:** `src/WinMon/Preferences/ChartPalettes.cs:120`, `:123`
- **Description:** ForTheme switches on the length of the theme name, then calls one of two helpers that switch on the name.
- **Why it is unnecessary:** Outside tests it runs only when the user changes the theme in Settings, so speed does not matter. A new theme must be placed in the right length branch, or it silently falls back to Classic.
- **Recommendation:** Use one switch on the theme name with 11 pairs and a Classic default. Delete the two helpers.
- **Benefit:** About 25 fewer lines and one flat table of pairs.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. ChartPaletteTests and SettingsLayoutTests cover the pairs. One flat switch may raise the CRAP complexity score, which the split probably aimed to lower.
- **Validation:** Searched for callers: SettingsWindow and ChartPaletteTests only. The CRAP triage note keeps literal dispatch for this method, and one literal switch still follows it.

#### A4-WA-36 · P3 · Settings selectors use six copied label records and turn labels back into numbers

- **Location:** `src/WinMon/Preferences/SettingsWindow.cs:47`, `:57`, `:65`, `:75`, `:1705`, `:1716`; `src/WinMon/Preferences/AppLanguages.cs:10`; `src/WinMon/Stress/StressTestView.xaml.cs:616`
- **Description:** Six records hold a value and a label for a drop-down. The peak window and retention lists instead hold plain translated text. Saving compares the selected text with each translated string to find the number.
- **Why it is unnecessary:** The records differ only in the value's type and name. The text comparison needs three label mappings that must stay in step with the lists.
- **Recommendation:** Add one Choice<T>(T Value, string Label) record with the ToString override, and use it for these lists. Give the peak window and retention choices their seconds as the value. Keep the drive, network, GPU and fan records, which carry device data.
- **Benefit:** About 50 fewer lines, and the saved number no longer depends on translated text.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. SettingsSaveCharacterizationTests selects the peak window and retention items by their text, and also with no selection. Those tests need a small update, and the defaults must stay.
- **Validation:** Read each record, both lists and both conversions. Checked the tests that set GaugePeakWindowSelector and the retention selector.

#### A4-WA-37 · P3 · Capture and alert number boxes are built in code and placed in empty XAML hosts

- **Location:** `src/WinMon/Preferences/AutoCaptureSection.Alerts.cs:14`, `:29`, `:141`; `src/WinMon/Preferences/AutoCaptureSection.xaml:157`, `:102`; `src/WinMon/Preferences/AutoCaptureSection.Targets.cs:17`; `src/WinMon/Preferences/AutoCaptureSection.cs:341`
- **Description:** Seven fixed text boxes are created as fields and then assigned to seven named ContentControls. The 1 to 300 range for seconds is also checked in two methods.
- **Why it is unnecessary:** The boxes never change after loading, and AGENTS.md puts layout in XAML. Each box needs a field, a host element and an assignment.
- **Recommendation:** Declare the seven boxes in XAML with one local style that matches Number(). Let TryReadCondition call TryReadSeconds, and keep its separate probe message. Keep Number() for the rule rows built in code.
- **Benefit:** Seven fewer host elements and assignments, a layout that is readable in one place, and one range check.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The look must stay the same, so check the auto-capture smoke images in both themes.
- **Validation:** Read the XAML and all three code files. The hosts have no other use.

#### A4-WA-38 · P3 · The run button state is copied across the four benchmark pages

- **Location:** `src/WinMon/Stress/StressTestView.xaml.cs:571`; `src/WinMon/DiskSpeed/DiskSpeedTestView.xaml.cs:327`; `src/WinMon/SpeedTest/SpeedTestView.xaml.cs:232`; `src/WinMon/MemorySpeedTest/MemorySpeedTestView.xaml.cs:102`; `src/WinMon/PerformanceTests/PerformanceTestPage.cs:14`
- **Description:** Three pages have the same SetRunButton method. The memory page repeats its body inside SetRunning.
- **Why it is unnecessary:** All four pages derive from PerformanceTestPage, which already owns the button and the label.
- **Recommendation:** Move SetRunButton to PerformanceTestPage as a protected method. Call it from the four pages.
- **Benefit:** About 20 fewer lines and one place for the button's colours.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The method bodies are the same.
- **Validation:** Compared the four bodies. WA-17 moved the Copy handler and chart text but not this method.

#### A4-WA-39 · P3 · Four string keys have no user in the app

- **Location:** `src/WinMon/Resources/Strings.resx:187`, `:354`, `:1769`, `:2160`; `tests/WinMon.Tests/MetricDetailsCharacterizationTests.cs:65`
- **Description:** Default, Info and ChartPreferences are not used anywhere. DetailCpuTemperatureSensor is used only by a test that checks the label is absent.
- **Why it is unnecessary:** Each key is kept in ten resx files and the generated class.
- **Recommendation:** Remove the three unused keys from all ten files and regenerate the class. For the fourth, drop that assertion too; the next line already checks that the sensor source is not shown.
- **Benefit:** 40 fewer resource entries to translate and keep in step.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. StringResourceTests checks that all files match, and the build finds any missed use.
- **Validation:** A script checked all 2,195 keys against the .cs, .xaml, .ps1 and .iss files. These four were then searched as properties, XAML references, indexers and quoted names. Dynamic lookups in Details, AiLocalizedPrompts and ChartPalettes were checked.

**Considered and rejected**

- Ask AI readers overlap with the MCP tools: The queries are already shared in MonCore and MonCore.Windows. The two hosts differ in text and transport, as AI-MCP-CAPABILITY-PARITY.md describes.
- Companion (CLI and MCP) recovery in UpdateRuntime: New updates never set CliExisted or McpExisted; only tests do. MCP.md and DEVELOPMENT.md state that recovery of old bundled transactions stays supported, so this is compatibility code. It can go when that support ends.
- Model guidance is sent in both the system text and the tool description: The repetition is real, but removing it can change how small local models choose a tool. That needs model runs, not reading.
- Per-source lists in AiDataTool and OfferedAiSources: All modes except Off offer the same sources, but tests offer subsets and the lists hold different facts.
- CpuTemperatureClient and NetworkMonitoringController are parallel state machines: Their skeletons match, but the sensor generation, scope fallback, setup states and diagnostics differ. A shared base would add more indirection than it removes.
- Delegate parameters in the background collection helpers: Each has one production caller, but the parameters are the seams the tests use.
- ReadProcessHistoryRequest and ReadNamedProcessRequest: Nearly the same, but process history alone rejects path characters. Merging saves about 8 lines and needs a flag.
- Repeated Show in Usage check in BackgroundTraffic and Processes: Two copies of a two-line lookup. Too small to report.
- SignatureName and DesktopSignatureName are used only by tests: Two one-line members. Too small to report.
- Dead XAML resources: Searched every x:Key in the src/WinMon XAML files for StaticResource, DynamicResource and quoted-string users. All have at least one. The calendar's DayTitleTemplateResourceKey is a framework key used by WPF, and the calendar PART_ names are template parts.
- Merge the whole row menu and More menu: Item order, eligibility gates and delegate call order differ and are covered by characterization tests. Only the identical control items are reported.
- Share the action bar XAML shell between four views: The buttons, handlers, summary fields and widths differ. A shared control would need many slots. WA-5 already shared the common code.
- Services and Usage menu routing: Left from WA-5. The recorded reason, the MenuRoutingCharacterizationTests, still holds.
- Flight Recorder selects several times while loading: A combo box may keep an equal string when its items are replaced, so the number of repeats could not be proved by reading. It happens only on a user action.
- Pop-out chart copies its history each tick: The list is bounded at 1,800 entries and exists only for open pop-outs.
- Remove the first array resize in UpdateTopProcesses: It is needed when every visible sample is a gap, because the later loop still reads one total per known group.
- Shared INotifyPropertyChanged base for rows: The rows raise changes in different ways on purpose, and only MetricDetails.cs repeats a six-line setter.
- ForFixture members in ConnectionsView: Used by diagnostics, tests and the benchmark. AGENTS.md asks for named internal members for this.
- Separate individual and grouped paths in ProcessGraphData: Justified by the measured per-tick cost.
- ReplyCharts name in AskAiPanel.xaml has no users: One unused x:Name is too small to report.
- AggressiveInlining on HandleSectionKeyDown: DEVELOPMENT.md and PERFORMANCE-HISTORY.md record the measurement that led to it.
- ClearResourceTrendsRequested awaits every handler through GetInvocationList: The app has one subscriber, but SettingsClearHistoryCharacterizationTests requires ordered, awaited handlers and snapshot behaviour.
- StressWorker accepts four or five arguments: The app always passes five, but StressWorkerProtocolTests uses the four-argument form. The saving is a few lines.
- Theme names are listed in four places: Each list holds different data, such as labels, colours and old aliases. Tests tie the lists to ThemeFinishes.Names.
- Internal properties that expose private controls in SettingsWindow: These are the named internal members that AGENTS.md asks for.
- Constant true fields in smoke JSON reports: Characterization tests read most of these reports, and they record which checks ran.
- Fixture windows are set up and closed in different ways: The setups differ in size and in what they must stop. The shared part is a few lines each.
- Three service bundle blocks in WinMon.csproj: MSBuild batching would be harder to read than three explicit blocks with clear error messages.
- Separate axis step functions in the benchmark charts: The charts use different step sizes on purpose.

### WinMon.Cli

The winmon terminal program: an interactive monitor and command-line reports. System.CommandLine commands write tables or JSON. The watch command runs MonCore.Headless sampling behind a Spectre.Console view and one owner-thread state object.

**Target:** net10.0-windows (net10.0-windows10.0.17763.0 for Store builds)  
**Dependencies:** MonCore.Windows, MonCore.Terminal (brings Spectre.Console and System.CommandLine), and source files linked from WinMon

#### A4-CLI-1 · P3 · The hardware report formats a section twice

- **Location:** `src/WinMon.Cli/HardwareReport.cs:14`, `:42`
- **Description:** HardwareReport.Text builds each section's name, details and item list inline. The Details method below it builds exactly the same string for the interactive table.
- **Why it is unnecessary:** The two expressions are identical, so a format change has to be made twice to keep the command and the Hardware tab the same.
- **Recommendation:** Use string.Join("\n\n", WindowsHardwareInfo.Format(inventory).Select(Details)) in Text.
- **Benefit:** 6 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The output is identical.
- **Validation:** Compared both expressions term by term. Text has one caller, Render.

#### A4-CLI-2 · P3 · Several parameters and members of the interactive code are set only by tests

- **Location:** `src/WinMon.Cli/InteractiveState.cs:118`; `src/WinMon.Cli/InteractiveMonitor.cs:215`, `:234`; `src/WinMon.Cli/ServicesTab.cs:24`; `src/WinMon.Cli/SnapshotReport.cs:55`; `src/WinMon.Cli/CliCommand.cs:14`
- **Description:** InteractiveState.Configure has no production caller. BuildView takes a top value that production always reads from state.Active.Top, and then assigns it back. ServicesTab.Build takes a top value that production always sets to 0. SnapshotReport.Create has an overload with history that only InteractiveAveragingTests calls. CliCommand has two Create methods, and the public one only forwards ten arguments.
- **Why it is unnecessary:** CLI-7 removed other members of this kind and is marked fixed, but these remain. The top value in ServicesTab.Build also brings a sort rule that can never apply in production.
- **Recommendation:** Remove the top parameters and let tests set state.Active.Top. Move Configure into the test project as a helper. Merge the SnapshotReport overloads. Merge the CliCommand overloads by making the clock an optional parameter.
- **Benefit:** About 35 fewer production lines.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Production behaviour does not change, but about 25 test calls need edits.
- **Validation:** Searched src, tests and tools for each name. Production passes state.Active.Top to BuildView and 0 to ServicesTab.Build. ActivityReport calls ServicesTab.BuildRows, not Build.

#### A4-CLI-3 · P3 · The key handler sorts by digit in two places and uses range tricks meant for hot loops

- **Location:** `src/WinMon.Cli/InteractiveState.cs:418`, `:745`, `:376`, `:510`, `:542`, `:507`, `:581`, `:750`
- **Description:** Handle checks for the digit keys 1 to 6 and calls SortFromShortcut. HandleShortcut does the same at the end for any key that types 1 to 6. Three methods are marked AggressiveInlining, and four range checks use unsigned subtraction.
- **Why it is unnecessary:** The code runs once per key press. A digit key that skipped the first check would reach HandleShortcut and do the same thing, because no step in between handles digits. The A to Z check guards a switch that already returns false for other keys.
- **Recommendation:** Delete the first digit check, the A to Z guard and the three attributes. Write the function-key and arrow-key ranges as 'is >= ConsoleKey.F1 and <= ConsoleKey.F5'.
- **Benefit:** About 10 fewer lines and simpler conditions.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The interactive input characterization tests cover the keys.
- **Validation:** Followed a D1 key press through every branch between the two checks. Strongest objection: number-pad digits need HandleShortcut. That is why it is the copy to keep.

#### A4-CLI-4 · P3 · Commands bypass the shared report helpers

- **Location:** `src/WinMon.Cli/ReportCommand.cs:29`; `src/WinMon.Cli/ActivityCommands.cs:53`; `src/WinMon.Cli/CliCommand.cs:55`, `:86`; `src/WinMon.Cli/CrashCommand.cs:32`; `src/WinMon.Cli/UsageArchiveCommand.cs:52`, `:16`, `:20`; `src/WinMon.Cli/HistoryCommands.cs:210`
- **Description:** ReportCommand has Json and DataPath helpers. Five commands still serialize with SnapshotReport.JsonOptions themselves, and usage-history builds its default path by hand. The rule that --days must be 1 or 7 is written in two files.
- **Why it is unnecessary:** The helpers do exactly what the copies do. Incident, history and traffic commands already use them.
- **Recommendation:** Call ReportCommand.Json and ReportCommand.DataPath in these places. Add one ReportCommand.Days option for the two day-range commands.
- **Benefit:** About 15 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The options object, path and error text are the same.
- **Validation:** Compared each call with the helper. The two --days options differ only in description, which can be an argument.

#### A4-CLI-5 · P3 · Incident rule validation is split into ten small methods

- **Location:** `src/WinMon.Cli/IncidentCommands.cs:394`, `:403`, `:414`, `:420`, `:442`, `:471`
- **Description:** CreateRecordRule calls four methods. One of them calls four more, and one of those calls another. NeedsNetwork wraps IsNetworkMetric as 'network ? true : ...'.
- **Why it is unnecessary:** Every method that CreateRecordRule reaches has one caller. The 69 lines from 394 to 462 hold six checks and one constructor call. The reader has to follow three levels to see which options are refused.
- **Recommendation:** Put the checks in CreateRecordRule in their current order, each as an if and a throw. Write NeedsNetwork as one expression.
- **Benefit:** About 35 fewer lines, with all option rules in one place.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Keep the order, because it decides which error the user sees.
- **Validation:** Checked the callers of each method in src and tests; none is called from a test. Strongest objection: this is only style. The evidence is the layering of one-caller methods and the line count.

#### A4-CLI-6 · P3 · Eight saved tab settings are copied by hand between two classes

- **Location:** `src/WinMon.Cli/CliPreferences.cs:15`; `src/WinMon.Cli/InteractiveState.cs:8`, `:220`, `:239`
- **Description:** Sort, Top, AppsOnly, Grouped, PinnedOnly, Workers, Status and TrafficSeconds are declared in both CliTabPreferences and TerminalTabState. RestorePreferences and CapturePreferences copy them one by one.
- **Why it is unnecessary:** A new setting needs edits in both classes and both copy methods, besides the merge. If one copy is missed, the setting is silently not saved.
- **Recommendation:** Let TerminalTabState hold one CliTabPreferences for the saved values. Restore stores 'source with { }' and capture returns 'Settings with { Pins = ... }'. Views read the value through Settings.
- **Benefit:** About 20 fewer lines and two fewer places to edit per setting.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The saved JSON type does not change, but view code and tests that read these properties need edits.
- **Validation:** Compared the property lists and both copy methods. CliTabPreferences.Merge compares old and new values for concurrent sessions, so it stays.

**Considered and rejected**

- Remove --no-color from hardware and crashes, where it has no effect: CLI-8 kept the options on purpose so existing scripts still parse.
- Simplify RetainedIncidentFolder: The lock, sequence numbers and deferred deletion protect saved incidents across restarts and open readers.
- Avoid serializing preferences twice per key press: It runs only when a key is pressed, and no measurement shows a cost.
- Remove the sample window pruning in ActivitySamples: It is five lines and limits how many full service frames stay in memory.

### WinMon.Mcp

A local stdio MCP server that gives agents Windows diagnostics, and the client registration used by its installer. One partial DiagnosticTools class holds the tools over a HeadlessRuntime. Separate classes handle responses, installer registration, client discovery and local approval.

**Target:** net10.0-windows (net10.0-windows10.0.17763.0 for Store builds)  
**Dependencies:** Microsoft.Extensions.Hosting 10.0.15, MonCore, MonCore.Headless, MonCore.Mcp (brings ModelContextProtocol), MonCore.Windows, and source files linked from WinMon and WinMon.Cli

#### A4-MCP-1 · P2 · The slot-owning worker block is still written out in each tool that cannot use the lease

- **Location:** `src/WinMon.Mcp/ProcessSignatureTools.cs:32`; `src/WinMon.Mcp/StartupTools.cs:19`; `src/WinMon.Mcp/SystemEventTools.cs:24`; `src/WinMon.Mcp/ResourceHealthTools.cs:43`; `src/WinMon.Mcp/DiagnosticTools.cs:163`; `src/WinMon.Mcp/IncidentTools.cs:133`
- **Description:** Six code paths wait for a slot, start a worker, release the slot when the worker ends, and wait for the worker with the caller's token. get_process_signature, get_startup_apps and get_system_events repeat the same block line for line. RunIncidentRead is already the shared form of it, but only for the incident slot. Five blocks also attach a continuation whose main job is to read the task's exception.
- **Why it is unnecessary:** This is the remaining part of MCP-2. The recorded reason was that a worker releases the slot, or the busy reply differs. That rules out the SlotLease helper, but not a second helper that owns the worker. The cost showed up straight after the audit: the change that queues parallel reads had to edit all six WaitAsync calls by hand. The exception-observing continuations do nothing here: only MonCore.Windows/Diagnostics/DiagnosticLog.cs subscribes to TaskScheduler.UnobservedTaskException, and WinMon.Mcp never uses DiagnosticLog. .NET does not end the process for an unobserved task exception.
- **Recommendation:** Generalize RunIncidentRead into RunWorkerAsync(slot, read, token), which waits, returns Busy(), runs the body, releases in finally and calls WaitAsync(token). Use it for signature, startup, system events and incident reads. RunIncidentRead keeps its exception mapping inside the body it passes. Drop the exception-observing continuations. In the health and hardware tools keep their own busy reply, and release the hardware slot in a finally.
- **Benefit:** About 40 fewer lines, and one place to change slot waiting.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The wait, release and cancellation order stays the same.
- **Validation:** Read all six blocks and searched src, tests and tools for UnobservedTaskException and OnlyOnFaulted. Strongest objection: a synchronous Windows call can outlive a cancelled request, so the worker must own the slot. The proposed helper keeps that. The health and hardware tools return different busy envelopes, so they only lose the continuation.

#### A4-MCP-2 · P2 · Hardware inventory text is checked by a second set of functions that repeats every field

- **Location:** `src/WinMon.Mcp/Responses.cs:351`, `:359`, `:366`, `:378`, `:391`, `:218`
- **Description:** HardwareProjection.Safe runs seven Project functions that clean and limit each section. It then runs seven Clipped functions that walk the same source fields again to decide whether anything was cut.
- **Why it is unnecessary:** Each string field and each 256-item limit is listed twice, once per pass. A new field added only to the first pass is cleaned but never reported as truncated. The two passes also repeat the identifier rule for serial number, volume label and adapter name.
- **Recommendation:** Clean and detect in one pass. Give Safe one captured 'clipped' flag, a local Text(value) that sets it when ClippedText(value) is true, and a local Limit(items) that sets it above 256 items. Reset the flag before each section and pass it to the existing Clipped helper.
- **Benefit:** About 40 fewer lines: the seven detection functions take 45 lines. Each field is then listed once.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. HardwareProjectionCharacterizationTests covers the changed flag, limits and identifier rule.
- **Validation:** Compared the fields in both passes section by section; they match today. Strongest objection: detection looks past item 256 and projection does not. That does not matter, because a list longer than 256 already sets the flag.

#### A4-MCP-3 · P3 · The archive failure filter is spelled out in six tools beside a method that already holds it

- **Location:** `src/WinMon.Mcp/RecordedDiagnosis.cs:399`; `src/WinMon.Mcp/ResourceArchiveTools.cs:44`, `:83`; `src/WinMon.Mcp/ResourceTrendTools.cs:53`; `src/WinMon.Mcp/RollingUsageTools.cs:40`; `src/WinMon.Mcp/DetailedHistoryTools.cs:98`; `src/WinMon.Mcp/IncidentTools.cs:141`; `src/WinMon.Mcp/TrendArchiveReader.cs:80`
- **Description:** IsArchiveFailure lists six exception types. Seven other catch filters in six files of the same partial class list the same six types by hand.
- **Why it is unnecessary:** IsArchiveFailure is a private static method of DiagnosticTools, so every one of these sites can already call it. Hand-kept copies caused a real fault before: MCP-1 was a missing InvalidDataException in one of them.
- **Recommendation:** Replace the seven filters with 'when (IsArchiveFailure(ex))'.
- **Benefit:** About 7 fewer lines and one list of archive failures.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The type lists are identical.
- **Validation:** Compared all seven lists with IsArchiveFailure. CaptureRuleTools and UsageArchiveTools use different lists, so they are left out.

#### A4-MCP-4 · P3 · The default data folder is built in five tools, and usage history has its own path check

- **Location:** `src/WinMon.Mcp/TrendArchiveReader.cs:10`; `src/WinMon.Mcp/CaptureRuleTools.cs:22`; `src/WinMon.Mcp/DetailedHistoryTools.cs:57`; `src/WinMon.Mcp/RollingUsageTools.cs:28`; `src/WinMon.Mcp/RecordedDiagnosis.cs:83`; `src/WinMon.Mcp/UsageArchiveTools.cs:72`
- **Description:** Five places write 'diagnosisDataDirectory ?? LocalApplicationData/WinMon'. UsageArchiveTools builds the same folder without the override. It also writes out most of IsLocalDiagnosticPath by hand.
- **Why it is unnecessary:** The path check has drifted. IsLocalDiagnosticPath rejects a second colon and a NUL character; the copy in get_usage_history does not. RecordedDiagnosis builds the resource-trends path itself although DesktopTrendsPath exists.
- **Recommendation:** Add one DesktopDataFolder property and use it in all six places. Call IsLocalDiagnosticPath from get_usage_history.
- **Benefit:** About 10 fewer lines and one rule for accepted paths.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. get_usage_history would refuse alternate data stream paths, as the other archive tools do.
- **Validation:** Searched WinMon.Mcp for LocalApplicationData. RecordedDiagnosis also handles an empty LocalApplicationData; keep that inside the property, where IsLocalDiagnosticPath still rejects the empty value.

#### A4-MCP-5 · P3 · Installer registration repeats its lock and catch blocks and keeps a lookup branch that cannot run

- **Location:** `src/WinMon.Mcp/InstallerRegistration.cs:227`, `:257`, `:290`, `:319`, `:353`, `:405`
- **Description:** WithLock contains the run-and-release block twice, once for an abandoned mutex. ReadCurrent and ReadClaudeConfiguration each have three catch blocks with the same body, and ReadRecords has two. GetArguments has a branch for Claude.
- **Why it is unnecessary:** ReadCurrent returns through ReadClaudeConfiguration for Claude before it calls GetArguments, and that is the only call. The Claude branch is therefore dead. CliSettingsStore.TryUpdate already shows the shorter way to accept an abandoned mutex.
- **Recommendation:** Catch AbandonedMutexException around WaitOne only, then run the operation once in try/finally. Merge the equal catch blocks with 'when (ex is ...)'. Replace GetArguments with the Codex argument list.
- **Benefit:** About 30 fewer lines in a 584-line file.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. No result code or message changes.
- **Validation:** Followed every path into GetArguments and checked the registration tests, which pass a fake runner and see only Codex 'get' calls through it. The record, fingerprint and pending checks protect entries that the user owns, so they are not part of this finding.

#### A4-MCP-6 · P3 · Console cancellation uses a lock and a flag only to protect a disposed token source

- **Location:** `src/WinMon.Mcp/Program.cs:21`, `:22`, `:23`, `:14`; `src/WinMon.Mcp/McpCommandLine.cs:14`
- **Description:** The update command creates a token source, a lock, a finished flag and a removable Ctrl+C handler. Program also checks for --installer-registration and then calls McpCommandLine, which checks for it again and calls back into Program.
- **Why it is unnecessary:** The lock and flag exist because a late Ctrl+C could cancel a disposed source. The process exits right after this block, and a source with no timer or wait handle does not need disposal. The registration callback is a round trip: all three McpCommandLine tests pass a delegate that only throws 'Must not register'.
- **Recommendation:** Do not dispose the source, and register a two-line handler that sets Cancel and calls Cancel(). Call RunInstallerRegistration directly from Program and drop the runRegistration parameter.
- **Benefit:** About 25 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Ctrl+C still cancels an update, and registration keeps the default Ctrl+C behaviour.
- **Validation:** Read Program, McpCommandLine and McpCommandLineTests. Strongest objection: registration must stay outside the handler, or Ctrl+C would be swallowed. The direct call keeps it outside.

#### A4-MCP-7 · P3 · About 20 UTC conversions remain although the response writer now converts every timestamp

- **Location:** `src/WinMon.Mcp/Responses.cs:193`; `src/WinMon.Mcp/ActivityTools.cs:72`, `:101`; `src/WinMon.Mcp/CrashTools.cs:84`; `src/WinMon.Mcp/IncidentCaptureTools.cs:118`; `src/WinMon.Mcp/IncidentTools.cs:166`; `src/WinMon.Mcp/SystemDiagnosis.cs:321`; `src/WinMon.Mcp/UsageArchiveTools.cs:50`
- **Description:** UtcTimestampConverter was added to Responses.Json and converts each DateTimeOffset when a response is written. The response projections still convert their own timestamps first.
- **Why it is unnecessary:** The converter's comment says every timestamp is converted once, where responses are written. The leftover calls contradict it and suggest that each new field needs its own conversion.
- **Recommendation:** Remove ToUniversalTime() where the value only goes into a response record. Keep it on request arguments and where the value is used in a calculation.
- **Benefit:** About 20 fewer calls, and one clear rule for new fields.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Both response paths pass Responses.Json to McpResponseBudget.Fit.
- **Validation:** Listed every ToUniversalTime call in the project and separated output-only calls from request normalization. DateTimeOffset equality compares instants, so the event de-duplication in AddEventContext does not depend on the offset.

#### A4-MCP-8 · P3 · The optional process identity rule is written five times

- **Location:** `src/WinMon.Mcp/DiagnosticTools.cs:146`; `src/WinMon.Mcp/PerformanceSampling.cs:62`; `src/WinMon.Mcp/NetworkTrafficTools.cs:169`; `src/WinMon.Mcp/ActivityTools.cs:89`; `src/WinMon.Mcp/DetailedHistoryTools.cs:49`
- **Description:** Five tools check that a start token and domain are given only with a PID, and that the PID, token and domain are valid. Two of them also require the token.
- **Why it is unnecessary:** ValidIdentity is shared, but the rule around it is copied as a three-line conditional in each tool.
- **Recommendation:** Add ValidOptionalIdentity(pid, token, domain, requireToken = false) beside ValidIdentity and call it from the five tools.
- **Benefit:** About 8 fewer lines and one identity rule.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The five conditions are equivalent apart from the required token.
- **Validation:** Compared the five conditions. get_process_details and get_process_signature always need a PID, so they are not included.

#### A4-MCP-9 · P3 · Request checks are forced inline in tools that run once per request

- **Location:** `src/WinMon.Mcp/DiagnosticTools.cs:77`, `:142`; `src/WinMon.Mcp/ActivityTools.cs:43`
- **Description:** Three argument checks are local functions marked AggressiveInlining, with a comment that they were inline before extraction.
- **Why it is unnecessary:** Each check runs once per MCP call, before work that waits for a sample and builds JSON. The hint cannot matter there. Equivalent checks in get_performance_history, sample_performance and get_process_network_traffic have no hint.
- **Recommendation:** Delete the three attributes, their comments and the two using lines. Also delete the PublishedUsage and PerformanceAggregate aliases in GlobalUsings.cs, which nothing in the project uses.
- **Benefit:** 10 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. An inlining hint does not change behaviour.
- **Validation:** Searched the project for AggressiveInlining and for each global alias. No performance note covers these three methods.

#### A4-MCP-10 · P3 · Incident files are listed by two copies of the same filter

- **Location:** `src/WinMon.Mcp/IncidentTools.cs:28`, `:34`; `src/WinMon.Mcp/RecordedDiagnosis.cs:140`, `:146`
- **Description:** list_incident_bundles and the diagnosis lookup both enumerate *.wmincident, skip links, check the token for each file and compare the extension again.
- **Why it is unnecessary:** The block is copied. The second extension check is also redundant: with EnumerationOptions, .NET matches the pattern exactly and ignores case on Windows.
- **Recommendation:** Add one IncidentFiles(folder, token) method that returns the files and checks the token, and use it in both places.
- **Benefit:** About 9 fewer lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The set of files stays the same.
- **Validation:** Compared both blocks. The old short-name matching that made extension checks necessary belongs to .NET Framework and MatchType.Win32, which neither call uses.

**Considered and rejected**

- Remove the environment switch and native-call guards in LocalMcpApproval: The design note requires the prompt to fail closed, and StdioTests uses the switch. It can only deny.
- Merge ClaudeDiscovery with CodexDesktopDiscovery: They look in different places and check different things. The Codex path checks package signature and links.
- Remove the static trend archive cache: It avoids reloading an unchanged archive for each page and is cleared at eight entries.
- Replace the per-type trimming switch in Responses: The result types keep different cursors and counts. A shared interface would add about as much code as it removes.
- Overlap between the Claude Code plugin and installer registration: None found. The plugin has a static .mcp.json that reads WINMON_MCP_EXE, and the installer edits the user's client configuration.
- Remove the slot wait and go back to an immediate busy reply: Clients send calls in parallel, and the wait keeps one archive in memory per slot. The reason is documented.

### WinMon.NetworkService

Windows service that attributes network traffic to processes for provisioned accounts. An ETW collector feeds a traffic ledger. A manager shares one collector between subscribers. A protected named pipe serves snapshots.

**Target:** net10.0-windows; net10.0-windows10.0.17763.0 in Store builds  
**Dependencies:** MonCore.Windows, TraceEvent 3.2.8, ServiceController 10.0.15

#### A4-NS-1 · P3 · Production classes carry overloads that only tests call

- **Location:** `src/WinMon.NetworkService/NetworkPipeServer.cs:25`; `src/WinMon.NetworkService/NetworkCollectorManager.cs:48`, `:82`; `src/WinMon.NetworkService/NetworkTrafficLedger.cs:180`; `src/WinMon.NetworkService/Program.cs:49`
- **Description:** NetworkPipeServer has a second constructor for callers that ignore the all-processes flag. NetworkCollectorManager has matching short overloads. NetworkTrafficLedger.HasLifetime is a variant of HasExitedLifetime.
- **Why it is unnecessary:** The service calls only the full forms. A LocalSystem service is easier to review when each entry point has one form.
- **Recommendation:** Move the short overloads into extension methods and a factory in the test project. Test the ledger through HasExitedLifetime and Snapshot, then delete HasLifetime.
- **Benefit:** Removes about 23 production lines and four entry points.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. No production call changes.
- **Validation:** Searched src, tests and tools. Program.cs passes the three-argument SubscribeAsync and two-argument Snapshot. Strongest argument against: the overloads keep about 40 test calls short. Test extension methods keep them just as short.

#### A4-NS-2 · P3 · NativeProcessOwners only forwards to a static class

- **Location:** `src/WinMon.NetworkService/EtwNetworkCollector.cs:677`; `src/WinMon.NetworkService/ProcessOwnerProbe.cs:10`
- **Description:** The collector takes an IProcessOwnerProbe so tests can fake it. The real implementation is a nested singleton whose two methods call the static ProcessOwnerProbe.
- **Why it is unnecessary:** The interface is needed, but the extra class is not. ProcessOwnerProbe can implement the interface itself.
- **Recommendation:** Make ProcessOwnerProbe a sealed class that implements IProcessOwnerProbe and has one shared instance. Delete NativeProcessOwners.
- **Benefit:** Removes about 12 lines and one call layer.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The process checks do not change. One test file calls the static methods and needs the instance.
- **Validation:** Searched for every use of both classes. Only EtwNetworkCollector.cs and ProcessOwnerProbeTests.cs use them. Strongest argument against: the gain is small. The adapter also has no behaviour to lose.

**Considered and rejected**

- Replace the null time provider in EtwNetworkCollector: The comment records a measured reason: it avoids a virtual call for each packet.
- FitSnapshot serializes each flow separately: WriteSnapshotAsync calls it only when the message is too large.
- Share the four dispose-and-clear blocks in NetworkCollectorManager: It would save about nine lines. The four blocks run under different shutdown conditions.

### WinMon.NetworkSetup

Elevated helper that installs, repairs and removes the network service. A pipe handshake authenticates the requester, then a transaction deploys, commits or rolls back. SetupHost supplies the operating system operations. The same sources are compiled into the other two helpers.

**Target:** net10.0-windows, NativeAOT  
**Dependencies:** No packages. Links six MonCore.Windows files through src/SetupHelper.props.

#### A4-NU-1 · P3 · The requester SID is read with hand-written token marshalling

- **Location:** `src/WinMon.NetworkSetup/PipeRequesterIdentity.cs:69`, `:94`, `:119`; `src/MonCore.Windows/Monitoring/ProtectedServiceIdentity.cs:183`; `src/WinMon.NetworkService/ProcessOwnerProbe.cs:41`
- **Description:** PipeRequesterIdentity.GetSid sizes and allocates native memory, reads a TOKEN_USER structure and converts the SID pointer. It needs two structs and one native import.
- **Why it is unnecessary:** WindowsIdentity does this in the framework. Two other security checks in the repository already read a process SID that way, with the same TOKEN_QUERY access.
- **Recommendation:** Build a WindowsIdentity from the opened token and pass its User value to AuthorizationPolicy.ValidateSid. Keep the process handle, creation-time check and ValidateSid.
- **Benefit:** Removes about 30 lines and all manual native memory from this file, in all three helpers.
- **Effort:** S (under 1 hour)
- **Regression risk:** Medium. This code decides which account is authorized. Run PipeRequesterIdentityTests and one NativeAOT publish.
- **Validation:** Compared the token access rights with ProcessOwnerProbe.cs. Program.cs in the same helper already uses WindowsIdentity. ValidateSid rejects a null or empty SID. Strongest argument against: working security code should not change for style. This change removes unmanaged memory handling and drops no check.

#### A4-NU-2 · P3 · SetupTransaction is asynchronous but never awaits

- **Location:** `src/WinMon.NetworkSetup/SetupService.cs:799`, `:809`, `:757`
- **Description:** Deploy, rollback and commit are plain Action delegates. CommitAsync and DisposeAsync run them synchronously and return completed tasks.
- **Why it is unnecessary:** The signatures suggest that commit or rollback can yield or be cancelled part way. Neither can happen. RemoveAsync and RevokeAsync also need await using for it.
- **Recommendation:** Use void Commit(CancellationToken) and IDisposable. Update the three production call sites and the tests.
- **Benefit:** Removes two completed-task returns and makes the commit order plain at each call. The gain is clarity, not line count.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Execution order stays the same. About 25 test calls need a mechanical edit.
- **Validation:** Read the whole class and every caller. No delegate returns a task. Strongest argument against: the edit touches many tests for a small gain. It is mechanical, and the compiler finds each call.

**Considered and rejected**

- Link MonCore.Windows ServiceControlNative into the setup helpers: ServiceControlNative.Handle implements WindowsServices.IServiceHandle, so linking it would pull more adapter code into the signed helpers. The helpers also need security, create and delete calls that it does not have.
- Remove the setup verb, nonce, ACL, reparse-point and signature checks: They protect an elevated process from a less privileged caller.
- Merge EnsureExactConfiguration into ReadExactConfiguration: It saves three lines and names the intent at the call site. Tests also use it.

### WinMon.SensorService

Windows service that reads CPU, board, GPU and NVMe sensors. A worker runs LibreHardwareMonitor calls under time budgets. A manager replaces failed workers. A protected named pipe serves snapshots.

**Target:** net10.0-windows; net10.0-windows10.0.17763.0 in Store builds  
**Dependencies:** MonCore.Windows, LibreHardwareMonitorLib 0.9.6, ServiceController 10.0.15

#### A4-SS-1 · P2 · The service keeps private copies of three wire types and converts between them

- **Location:** `src/WinMon.SensorService/SensorReading.cs:7`, `:20`, `:30`; `src/WinMon.SensorService/SensorPipeServer.cs:96`; `src/MonCore.Windows/Monitoring/SensorServiceProtocol.cs:42`
- **Description:** SensorReading, SensorCollectorQuality and SensorCollectorSnapshot have the same fields and values, in the same order, as CpuSensorReading, SensorServiceQuality and SensorSnapshot. ToWire copies one set into the other for each snapshot request.
- **Why it is unnecessary:** The conversion changes nothing. The private snapshot already contains the wire types for fans, package power and hardware sensors, so it does not isolate the service from the protocol. Each new field must be added in three places.
- **Recommendation:** Use SensorSnapshot, CpuSensorReading and SensorServiceQuality in the provider, worker and manager. Delete the private types and ToWire. Move the "not-refreshed" constant into the provider.
- **Benefit:** Removes about 60 lines: most of the 44-line SensorReading.cs and the 23-line ToWire. One mapping step disappears from each snapshot request.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The JSON stays the same, and the compiler finds every rename. About 37 test lines in six files use the old names.
- **Validation:** Compared every field and enum value in both files, and searched src, tests and tools for the names. Strongest argument against: a private model lets the protocol change alone. The two have to change together today because every field is copied one to one.

**Considered and rejected**

- Remove CleanupReturnedWithin and IsCompleted: Only tests use them, but they read private watchdog state. Moving them saves about seven lines and would expose the fields instead.

### WinMon.SensorSetup

Elevated helper that installs the sensor service and the pinned PawnIO driver. The NetworkSetup sources built with SENSOR_SETUP, plus PawnIoInstaller.

**Target:** net10.0-windows, NativeAOT  
**Dependencies:** No packages. Links NetworkSetup and PawnIoPrerequisite.cs.

No supported finding.

### WinMon.CollectionService

Windows service that records resource trends and app traffic while the desktop app is closed. One archive session runs the sampler, the recent-history recorder, the traffic recorder and the optional sensor reader.

**Target:** net10.0-windows; net10.0-windows10.0.17763.0 in Store builds  
**Dependencies:** MonCore.Windows, ServiceController 10.0.15

#### A4-CS-1 · P3 · Two optional-service clients repeat the same connect and retry loop

- **Location:** `src/WinMon.CollectionService/CollectionTrafficRecorder.cs:83`, `:103`; `src/WinMon.CollectionService/CollectionSensorReader.cs:39`, `:53`
- **Description:** CollectionTrafficRecorder and CollectionSensorReader each connect, subscribe, poll every two seconds, warn once on failure and retry after a minute. Both list the same eight exception types and the same two intervals.
- **Why it is unnecessary:** The recovery rules must stay equal in two places. An exception missing from one list would end that loop without a retry.
- **Recommendation:** Add one helper that owns the retry loop, the exception filter and the single warning. Pass it a delegate for one connected session, a reset action and the warning text.
- **Benefit:** Removes about 16 lines and leaves one exception list.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. CollectionSensorReaderTests and the traffic recorder tests cover connection loss and retry.
- **Validation:** Compared both loops line by line. The differences are the poll body, the reset and the message. Strongest argument against: two short loops are easy to read. The long exception filter is the part that can drift.

**Considered and rejected**

- Remove the AllProcesses connection adapter: It selects the all-processes subscription behind the common interface. A connect delegate would need its own cleanup on failure and save about seven lines.

### WinMon.CollectionSetup

Elevated helper that installs the background collection service. The NetworkSetup sources built with COLLECTION_SETUP. src/SetupHelper.props holds the shared settings and links.

**Target:** net10.0-windows, NativeAOT  
**Dependencies:** No packages. Links NetworkSetup.

No supported finding.

**Considered and rejected**

- Replace the COLLECTION_SETUP and SENSOR_SETUP conditions with run-time options: Compile-time selection keeps each signed helper limited to its own service.

### CpuTemperatureProbe

Developer tool that reads CPU temperature through the real sensor provider and prints JSON. One file, tools/CpuTemperatureProbe.cs, linked into a small project.

**Target:** net10.0-windows  
**Dependencies:** WinMon.SensorService

No supported finding.

### TemperatureProbe

File-based hardware spike that logs unprivileged temperature and throttle readings as CSV. One file run with dotnet run. It is documented as outside the app and verification.

**Target:** net10.0-windows  
**Dependencies:** None

No supported finding.

### WinMon.NetworkProbe

ETW prototype that checks kernel byte accounting against a loopback worker. The parent process captures ETW events. A child process runs ten socket scenarios.

**Target:** net10.0-windows  
**Dependencies:** TraceEvent 3.2.8

#### A4-NP-1 · P2 · The capture half of the prototype repeats a test of the shipping collector

- **Location:** `tools/WinMon.NetworkProbe/NetworkCapture.cs:9`; `tools/WinMon.NetworkProbe/Program.cs:68`, `:187`; `tests/WinMon.NetworkService.Tests/NativeNetworkCollectorTests.cs:18`, `:63`
- **Description:** The probe was the first step towards the network service. It has its own ETW session, byte counters, loss reader and JSON report. The service has since shipped with its own collector.
- **Why it is unnecessary:** The explicit NativeNetworkCollectorTests run the same ten scenarios against the shipping collector and require exact byte totals, zero lost events and session cleanup. They use only the probe's --worker mode. The prototype capture proves a collector that nobody ships, yet it is built, tested and held to 80% coverage in normal verification.
- **Recommendation:** Keep SocketWorkload and the --worker entry as the test workload. Remove NetworkCapture, TraceSessionStatistics, the report code and their tests. If the raw payload PID and real-time buffer checks still matter, move them into NativeNetworkCollectorTests first. Update the README, DEVELOPMENT.md and CAPTURE-INFO.md.
- **Benefit:** Removes about 500 tool lines (218 + 82 + about 200 in Program.cs) and about 400 test lines.
- **Effort:** M (1–4 hours)
- **Regression risk:** Medium. The probe checks the raw payload PID and lost real-time buffers, which the service test does not. The owner should confirm that the prototype evidence is no longer needed.
- **Validation:** Read the probe and the whole service test, and searched all references. Strongest argument against: the probe is an independent check of TraceEvent accounting, and CAPTURE-INFO.md suggests reusing it. The reused part is the worker, and a new TraceEvent version is better checked through the shipping collector.

#### A4-NP-2 · P3 · The README and a row type still describe the removed ledger

- **Location:** `tools/WinMon.NetworkProbe/README.md:49`; `tools/WinMon.NetworkProbe/NetworkCapture.cs:218`
- **Description:** NP-1 replaced the multi-process ledger with one worker lifetime. The README still says tests cover PID reuse, capacity, pruning and tombstone eviction. NetworkLedgerRow repeats the same worker PID and creation time in every row.
- **Why it is unnecessary:** Readers will look for code and tests that no longer exist.
- **Recommendation:** Rewrite the README paragraph for the single worker. Rename the row to match its content. Skip this if the capture half is removed.
- **Benefit:** Corrects one paragraph and one name.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Documentation and an internal name only. The JSON field names can stay.
- **Validation:** Compared the README with NetworkCapture.cs and the test file list. Strongest argument against: it is a small documentation fix. It is left over from a finding recorded as fixed.

### WinMon.Performance

UI benchmark that measures refresh time, allocation and rendered pixels of the real WinMon window. One console program that opens a MainWindow with fixture data, times frames with thread cycle counts and writes a JSON report. HistoryLayout is a separate layout mode.

**Target:** net10.0-windows  
**Dependencies:** WinMon through InternalsVisibleTo

#### A4-PF-1 · P3 · Four save and read measurements repeat the same loop and report

- **Location:** `tools/WinMon.Performance/Program.cs:427`, `:557`, `:586`, `:628`
- **Description:** The trend archive, restart history, normal history and investigation history each time five saves and five reads. Each creates two lists, times both steps, records the file size and count, deletes the file and reports the same six fields.
- **Why it is unnecessary:** The only real differences are the save and read calls. The frame loop was already shared by PF-1, but this second loop was not.
- **Recommendation:** Add one helper that takes a path, a save function and a read function that returns the restored count. It returns the timings, file size and count. Keep the extra restore work of the investigation case outside the timed read.
- **Benefit:** About 50 fewer lines, and all four cases stay measured the same way.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Keep the timed regions and the JSON names unchanged so results stay comparable with the history.
- **Validation:** Compared the four loops, their timed regions and their report objects. PF-1 covered the frame timing loop only.

### WinMon.AppExitHost

A child process that lets WinMon.Tests check app exit codes and diagnostic start-up failures. A small executable that starts the real App with a scenario argument and writes what it observed to a file.

**Target:** net10.0-windows  
**Dependencies:** WinMon

#### A4-EH-1 · P3 · The diagnostic host starts a process for each mode to test one shared failure path

- **Location:** `tests/WinMon.AppExitHost/DiagnosticHost.cs:15`, `:105`; `tests/WinMon.Tests/AppDiagnosticHostCharacterizationTests.cs:14`, `:22`
- **Description:** AppDiagnosticHostCharacterizationTests runs 11 cases and each starts a new process. Eight are the same test with a different smoke mode name. The host makes the output folder impossible to create, so the app fails on its first Directory.CreateDirectory call.
- **Why it is unnecessary:** For six of the eight modes that call runs before the mode switch, so the mode cannot matter. The features and full modes make the same call as they start their capture, and the error reaches the same catch.
- **Recommendation:** Keep one ordinary mode and the recover, locked and services cases. Remove the other seven mode cases and the host mode mapping only they use.
- **Benefit:** The mode matrix takes 6.7 s of the fixture's 8.9 s for eight process starts. Removing seven saves about 6 s per run (6.7 x 7/8), plus about 20 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The shared failure path keeps a test, and Verify.ps1 still checks for failure.txt in real smoke runs.
- **Validation:** Read the host, the test and App.RunDiagnosticsAsync, and took timings from artifacts/verify/freeze-tests. The counter-argument is that the matrix proves each argument is recognised. The smoke modes in Verify.ps1 prove that with real output.

### MonCore.Tests

Tests the portable monitoring library and its assembly boundary. Flat NUnit fixtures. Many areas have a feature fixture and a later characterization fixture.

**Target:** net10.0  
**Dependencies:** MonCore, MonCore.Ai, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-MCT-1 · P2 · Tests pin accidental NullReferenceExceptions for null-forgiven inputs

- **Location:** `tests/MonCore.Tests/ConnectionTrafficCharacterizationTests.cs:344`; `tests/MonCore.Tests/CaptureRuleCharacterizationTests.cs:336`, `:458`; `tests/MonCore.Tests/ConnectionFlowCharacterizationTests.cs:202`; `tests/MonCore.Tests/IncidentEventMappingCharacterizationTests.cs:261`; `tests/MonCore.Tests/IncidentLifecycleCharacterizationTests.cs:233`, `:256`; `tests/MonCore.Tests/IncidentReadingCharacterizationTests.cs:261`; `tests/MonCore.Tests/RestartHistoryReadTests.cs:438`, `:449`; `tests/MonCore.Tests/ConnectionCsvCharacterizationTests.cs:182`
- **Description:** Ten tests pass null to non-nullable parameters with null!, or a corrupt default owner in one case, and require the crash that results. A few of their cases expect ArgumentNullException instead. Six more cases in the CSV failure test do the same.
- **Why it is unnecessary:** A NullReferenceException here is a side effect of evaluation order. It is not a contract. The tests break if the code adds an argument check or reorders two reads.
- **Recommendation:** Delete the ten tests. In the CSV test, delete cases 2 to 7 and their switch arms, and keep cases 0 and 1.
- **Benefit:** Removes about 180 lines and 42 test cases. Production code can then validate or reorder without test changes.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test code changes. The remaining cases still cover the documented exceptions.
- **Validation:** All NullReferenceException uses in the nine projects were listed and read. No code in src or tools catches or mentions this exception. Strongest counter-argument: the CSV cases also prove that the original file survives. Cases 0 and 1 and CsvExportTests.FailedWrite_PreservesExistingFileAndRemovesTemporaryFile prove the same thing. The early gate check in the lifecycle test is covered by CaptureChanges_EarlyEligibilityFailureSkipsCorruptLaterInventoryOwners. Tests that check state after the failure, such as those in NetworkOwnerCacheTests, are not included. The third audit fixed this pattern in other projects but did not list these.

#### A4-MCT-2 · P3 · Nine older tests are subsets of characterization tests

- **Location:** `tests/MonCore.Tests/ConnectionQueryTests.cs:224`, `:122`; `tests/MonCore.Tests/ScopedCaptureRulesTests.cs:53`, `:69`; `tests/MonCore.Tests/IncidentEventMapperTests.cs:18`, `:39`, `:62`; `tests/MonCore.Tests/IncidentTimelineTests.cs:200`, `:221`
- **Description:** Nine tests check behaviour that a later characterization fixture checks with the same or tighter inputs.
- **Why it is unnecessary:** A change to one rule needs edits in two fixtures, and the second failure adds no information.
- **Recommendation:** Delete the nine tests. Keep the other tests in the four files.
- **Benefit:** Removes about 135 lines and 12 test cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. A named test covers each deleted one.
- **Validation:** Pairs in order: NoCurrentWindowsIdentityRetainsTotalsWithoutNumericRates(false); FirstDuplicateReadingControlsCounterValidity(false); Observe_ServiceSelectionPreservesExactFrameAlignmentAndGroupEligibility (shared, wall, valid); Observe_EachNetworkMemberRequiresWindowsIdentityAndBothRateDirections(token) with Observe_ScopedNetworkPreservesItsQualityMask(None); EventOrderAndContainingIntervalStateRemainIndependentAcrossEvents; CompetingPlacementsNeedMoreThanOneMillisecondDifference(1001); OutsideIntervalsUseNearestObservationMomentRatherThanExtrapolating(20); CaptureChanges_UsesFullInventoriesRatherThanCompactedOrCurrentSampleReadings with CaptureChanges_ResultsStayFrozenAcrossLaterPairsAndUsageMutations; CaptureChanges_IncompleteSamplesOrInventoriesKeepTheTransitionUnknown. Counter-argument: the older inputs differ slightly. The differences do not reach another branch. Pairs with a real difference were left out.

#### A4-MCT-3 · P3 · Two newer file tests lack the Integration category

- **Location:** `tests/MonCore.Tests/FrozenAppRuleTests.cs:115`; `tests/MonCore.Tests/ResourceTrendSnapshotTests.cs:66`
- **Description:** Both tests write and read real files in the temp folder but run in the Unit scope.
- **Why it is unnecessary:** docs/DEVELOPMENT.md puts file persistence in Integration. The third audit fixed this as MCT-1 (f94c21b8), and these tests bring the pattern back.
- **Recommendation:** Add [Category("Integration")] to both tests.
- **Benefit:** Two added lines. The Unit scope of this project is again free of the file tests this scan can detect.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The full run still includes both tests.
- **Validation:** A script listed every untagged test in the project whose body matches a file, pipe or process call. Only these two matched. The scan does not see access hidden in helpers. Counter-argument: the tests are fast. The documented rule is about filesystem use and not about time.

#### A4-MCT-4 · P3 · Eight more older tests are covered by later table tests

- **Location:** `tests/MonCore.Tests/UsageArchiveTests.cs:192`; `tests/MonCore.Tests/ServiceTreeTests.cs:128`; `tests/MonCore.Tests/ProcessNetworkSessionTests.cs:430`, `:262`; `tests/MonCore.Tests/PortableIdentityTests.cs:196`, `:55`; `tests/MonCore.Tests/MonitorSessionTests.cs:504`; `tests/MonCore.Tests/MonitorHistoryTests.cs:59`
- **Description:** Eight tests check behaviour that a later test in the same or a sibling fixture checks with the same or tighter assertions.
- **Why it is unnecessary:** A rule change needs edits in two places, and the second failure adds no information.
- **Recommendation:** Delete the eight tests.
- **Benefit:** Removes about 138 lines and 8 cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. A named test covers each deleted one.
- **Validation:** Pairs in order: InvalidSavedStateCannotReplaceExistingData(negative gpu) with Restore_AcceptsInclusiveNumericLimitsAndRejectsNonfiniteOrOutsideValues(gpu); ServiceTreeCaptureTests.Capture_UnavailableFramesPreserveSampleMetadataWithoutReadingProcessesAndForgetOwners; Add_InvalidHeaderUsesAvailableClockAndPreservesRecovery(frequency, true); Add_ReplayDoesNotCommitCountersOrStreamIdentity(duplicate); RestartHistorySaveTests.Save_UnsupportedMetadataShortCircuitsBeforeClockOrTemporaryFile(domain); ProcessRankingTests.Rank_PolicySwitchesDoNotReuseKeysOrMutateReturnedGroups; SourceThatCannotReset_IsReplaced and UnrelatedCancellation_ReportsFailureAndContinuesSampling; Samples_IsSharedUntilHistoryChangesAndEarlierCopiesStayStable. None of these is in the earlier finding about nine tests. Counter-argument: SuccessfulCapture_ClearsAnEarlierFailure is the simplest form of its rule, where the source resets normally. UnrelatedCancellation covers the normal reset, and SourceThatCannotReset uses the same exception with the same final checks.

#### A4-MCT-5 · P3 · Restart history tests copy a sample builder and a chunk reader

- **Location:** `tests/MonCore.Tests/RestartHistoryTests.cs:654`, `:689`, `:618`; `tests/MonCore.Tests/RestartHistoryReadTests.cs:30`; `tests/MonCore.Tests/RestartHistorySaveTests.cs:303`; `tests/MonCore.Tests/InvestigationHistoryTests.cs:61`
- **Description:** OldRich repeats Rich and differs only in the properties that it skips. The loop that walks the file header and chunks is written four times.
- **Why it is unnecessary:** A new persisted property or a header change needs the same edit in several places. The latest format change already edited the OldRich copy.
- **Recommendation:** Give Rich an optional list of property names to skip and delete OldRich. Make Chunks internal, add the payload length to its result, and use it in the other three places.
- **Benefit:** Removes about 50 lines: 20 from OldRich and 30 from the chunk loops.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test helpers change. The old fixture tests still compare against fixed files.
- **Validation:** Both builders compared line by line. Skipping names keeps the same numbering, so the fixture values do not change. Counter-argument: OldRich is frozen to match old files, and a shared builder could drift. OldRich already calls the shared Value and Settable helpers, so it is not independent today.

#### A4-MCT-6 · P3 · Four more older traffic and CSV tests are covered by characterization tests

- **Location:** `tests/MonCore.Tests/ConnectionTrafficTotalsTests.cs:55`; `tests/MonCore.Tests/IncidentTrafficTests.cs:41`, `:120`; `tests/MonCore.Tests/CsvExportTests.cs:180`; `tests/MonCore.Tests/ConnectionTrafficCharacterizationTests.cs:275`; `tests/MonCore.Tests/IncidentReadingCharacterizationTests.cs:109`, `:183`; `tests/MonCore.Tests/ConnectionCsvCharacterizationTests.cs:107`
- **Description:** Four tests in three older fixtures check behaviour that the connection and incident characterization fixtures check with the same or exact assertions.
- **Why it is unnecessary:** The same rule is tested in two places, and the older test adds no case.
- **Recommendation:** Delete the four older tests.
- **Benefit:** Removes about 78 lines and 7 test cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Each deleted assertion has a named replacement.
- **Validation:** Traffic totals: Build_NegativeOrDecreasingCounters covers resets, Build_ScansLaterQuality covers a missing middle capture, Build_UnavailableEnd covers a null end, and Build_UnusableHistory covers a period without a baseline. Quality: the four values are cases of ProcessReadings_ProcessQualityGates. Owners: ProcessReadings_PreservesMetadataPriority checks that the exact owner wins over the cached one and that a cached owner loses its CPU, memory, disk and GPU readings. CSV: OwnerTextKeepsFormulaProtection, OwnerLookupUsesExactNonNullToken, NullOwnerDisplayFields and EmptyOrUnavailableFrames compare the full text. Counter-argument: the CSV test alone writes true for both address families and an IPv6 local address. The two availability columns are written independently, and the local and remote addresses use the same formatting, so no separate branch loses its test.

**Considered and rejected**

- Delete ConnectionQueryTests.MissingSiblingTrafficMarksKnownTotalsIncomplete: The characterization test uses zero counters, so it does not prove that known non-zero totals remain.
- Delete null-input tests that check later state: Tests in NetworkOwnerCacheTests, ProcessNetworkSessionTests, ProcessRankingTests, ResourceTrendIngestionTests, RestartHistorySaveTests and ServiceTreeCaptureTests also check recovery after the failure.
- Merge the network owner tests of MonitorSessionTests and NetworkOwnerCacheTests: The session tests run the sampling loop, frame wiring and kept captures. The cache tests call AttachNetworkOwners directly.
- Delete the other similar ServiceTreeTests: Shared unchanged groups, a stale catalog process, a newer parent and a restarted host each check a condition that ServiceTreeCaptureTests does not repeat. Only the unavailable-frame test was a proven duplicate.
- Delete UsageArchiveTests.MeasureArchiveOverhead: It is an explicit measurement that docs/PERFORMANCE-HISTORY.md and tools/TestResults.ps1 name.
- Delete IncidentRecordingTests.Save_InvalidRecordingPreservesExistingFileAndLeavesNoTemporary: Other tests cover the version check only through Load. This is the only test that Save checks the header.
- Delete RestartHistoryTests.Save_PastTheDeadlineLeavesNoFile: The later test saves no samples. This one also stops the chunk loop before the final deadline check.
- Delete the other IncidentTrafficTests: They cover the gap gate, ranking of a missing rate below a known rate, recovery through ProcessNetworkSession, and a traffic-only owner in Compare. The reading characterization tests do not cover these.

### MonCore.Windows.Tests

Tests the Windows adapter and the collection service recorder. Flat NUnit fixtures with fake native readers.

**Target:** net10.0-windows; Store build net10.0-windows10.0.17763.0  
**Dependencies:** MonCore.Windows, WinMon.CollectionService, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-MWT-1 · P2 · Older ValidateSnapshot tests repeat the snapshot characterization fixture

- **Location:** `tests/MonCore.Windows.Tests/NetworkServiceClientTests.cs:71`, `:82`, `:99`, `:136`, `:152`, `:159`; `tests/MonCore.Windows.Tests/SnapshotValidationCharacterizationTests.cs:95`
- **Description:** Six tests in NetworkServiceClientTests call ValidateSnapshot directly. SnapshotValidationCharacterizationTests checks the same rules with finer boundaries.
- **Why it is unnecessary:** Each validation rule must be maintained in two fixtures. The older fixture has no rule of its own.
- **Recommendation:** Delete the six ValidateSnapshot tests. Keep the pipe, configuration and ValidateResponse tests, and keep the Valid helper that the pipe test uses.
- **Benefit:** Removes about 100 lines and 8 test cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Every deleted input has a matching case that also checks the exception message.
- **Validation:** Each assertion was matched by reading. Acceptance and generation: GenerationAndSequenceRequirementsFollowAvailability. Failure codes: DefinedCollectorFailuresRequireUnavailableQuality. Reasons: KnownIncompleteReasonsRequireTheIncompleteFlag. Clock and windows: WindowsRetainTheirOrderedInclusiveBoundaries and the frequency cases. Row limit: ProcessRowsKeepTheirInclusiveCapacity. Rates: RatesKeepTheirFiniteNonnegativeOrMissingContract. Flows: FlowUniquenessUsesTheExistingFivePartIdentity and the malformed cases. Counter-argument: the old tests combine two known reasons in one value. The new fixture accepts 255, which is all known reasons together.

#### A4-MWT-2 · P3 · Two hardware fixtures define the same fake query and probe

- **Location:** `tests/MonCore.Windows.Tests/WindowsHardwareInventoryTests.cs:209`, `:220`; `tests/MonCore.Windows.Tests/HardwareDiskCharacterizationTests.cs:599`, `:612`
- **Description:** Both fixtures implement IHardwareQuery as a dictionary with an OnRead hook. Both implement IHardwareProbe with almost the same fixed readings.
- **Why it is unnecessary:** A change to either interface needs two edits.
- **Recommendation:** Move one Query and one Probe to an internal file in this project. Let the disk fixture record its calls through the OnRead hook or a Calls list on the shared Query.
- **Benefit:** Removes about 30 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The disk tests assert only the disk section, so the different probe defaults do not affect them.
- **Validation:** Only these two files implement IHardwareProbe in tests. Counter-argument: the disk Query filters its call log to disk providers. That filter can stay in the shared Calls list or in the disk assertions.

#### A4-MWT-3 · P3 · Three checks pin accidental NullReferenceExceptions

- **Location:** `tests/MonCore.Windows.Tests/NetworkTableAcquisitionCharacterizationTests.cs:284`; `tests/MonCore.Windows.Tests/SnapshotValidationCharacterizationTests.cs:101`; `tests/MonCore.Windows.Tests/HistoryEventXmlCharacterizationTests.cs:268`
- **Description:** Two tests and one assertion require a NullReferenceException for a null that the signature forbids.
- **Why it is unnecessary:** The crash is not a contract, and the tests block a normal argument check.
- **Recommendation:** Delete the two tests. In NullInputsRetainTheirExceptionPrecedence, delete the NullReferenceException assertion and the result check after it.
- **Benefit:** Removes about 15 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test code changes.
- **Validation:** A null snapshot cannot reach ValidateSnapshot from the pipe. SnapshotAsync throws InvalidDataException first when the response has no snapshot. No code in src or tools mentions NullReferenceException. The third audit fixed this pattern in other projects but did not list these.

#### A4-MWT-4 · P3 · Older policy and history event tests repeat newer fixtures

- **Location:** `tests/MonCore.Windows.Tests/ProtectedServicePolicyTests.cs:135`, `:162`, `:43`; `tests/MonCore.Windows.Tests/WindowsHistoryEventReaderTests.cs:58`
- **Description:** Three older tests are covered by newer tests, and one test repeats seven checks that sit just below it.
- **Why it is unnecessary:** The newer tests check the same rules with exact messages and exact order.
- **Recommendation:** Delete the first, second and fourth tests. In ValidateUsers_RequiresExplicitCanonicalSidsAndDeduplicates keep only the null and not-a-sid checks.
- **Benefit:** Removes about 74 lines: 27, 25, 8 and 13, plus one unused using.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. A named test covers each deleted check.
- **Validation:** First: AMatchingInstallationBoundaryIsCheckedOnceAndNoParentIsVisited and AncestorsAreValidatedBeforeEveryNestedEntryAndBeforePolicyDeserialization. Second: PolicySizeBoundaryIsCheckedBeforeParsingAndClosesTheReadHandle(0), ParsingAndUserValidationKeepTheirDistinctErrorsAndReleaseTheFile(null) and ProtectionFailureKeepsItsExceptionAndPreventsReadingThePolicyOrRejectedSubtree(root). Third: RawUserCountIsBoundedBeforeDuplicateRemoval, BroadPrincipalsAreRejectedWithTheExplicitAccountError and MissingOrOverlongUserIdentifiersKeepTheirValidationError. Fourth, in HistoryEventXmlCharacterizationTests: SeverityRetainsItsExactMapping(1), ValidProcessIdsRequireAndRetainPositiveHexCreation, AllDescendantDataUseLastValidValuesAndInvalidPidDoesNotEraseEarlierValue and MessageKeepsOnlyTheBoundedFirstLine(crlf). Counter-argument: the fourth test checks all fields on one realistic event. The parser reads each field on its own, so the combination reaches no other branch.

#### A4-MWT-5 · P3 · A hardware test pins the order in which row values are read

- **Location:** `tests/MonCore.Windows.Tests/HardwareDiskCharacterizationTests.cs:531`, `:588`
- **Description:** The test puts callback objects in the hardware rows and requires 16 field reads in one exact order, including two repeated reads.
- **Why it is unnecessary:** The rows are dictionaries that already hold the values. Read order has no effect on the result, so the test only blocks harmless reordering.
- **Recommendation:** Delete the test and the TextValue helper.
- **Benefit:** Removes about 49 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test code changes.
- **Validation:** WmiHardwareQuery copies the values into a HardwareRow before the projection starts. The one result assertion, MediaType 4, is repeated in AllFourQueriesRetainTheirExactOrderScopesAndPropertyProjection. Query order and cancellation between queries can matter, and other tests keep them. Counter-argument: the order decides which bad value fails first. InvalidPrimaryNumberNeverJoinsStorageOrPartitions shows that bad values become null instead of failing.

#### A4-MWT-6 · P3 · Three small tests repeat another test or test only .NET

- **Location:** `tests/MonCore.Windows.Tests/NetworkSetupPackageTests.cs:280`; `tests/MonCore.Windows.Tests/NetworkProbeSamplerTests.cs:77`; `tests/MonCore.Windows.Tests/ServiceControlCharacterizationTests.cs:393`; `tests/MonCore.Windows.Tests/NetworkSetupPipeTests.cs:31`; `tests/MonCore.Tests/ResourceTrendSnapshotTests.cs:100`
- **Description:** The first test repeats SetupWireRejectsOversizedFramesBeforeReadingPayload. The second repeats ProbeTargetsAcceptAddressesAndHostNamesOnly, which sits with the MonCore code it tests. The third compares TimeProvider.System with Stopwatch and calls no WinMon code.
- **Why it is unnecessary:** The first test is linked into three projects and runs three times. The third can fail only if .NET changes.
- **Recommendation:** Delete the three tests. First add the URL, two-host, port and trailing newline rows to ProbeTargetsAcceptAddressesAndHostNamesOnly.
- **Benefit:** Removes about 32 lines after the four rows move.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The distinct input rows move first.
- **Validation:** Both wire tests send only a length of MaximumMessageBytes + 1 and expect InvalidDataException. They differ only in the reply or request type, which is not reached. Counter-argument for the third: the service code relies on this conversion. That is documented .NET behaviour, and the timeout tests in the same fixture use the project code.

**Considered and rejected**

- Share the Value and Item structs of the counter array tests: Each copy is 13 lines and describes a separate native layout. The saving is too small.
- Merge NetworkTableReuseTests with NetworkTableAcquisitionCharacterizationTests: They test ReadInto and ReadTable. The first covers buffer reuse, and the second covers a first read.

### MonCore.Headless.Tests

Tests the headless, terminal and MCP hosts together. A small set of NUnit fixtures.

**Target:** net10.0  
**Dependencies:** MonCore.Headless, MonCore.Terminal, MonCore.Mcp, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

No supported finding.

**Considered and rejected**

- Share the two traffic fakes and merge the assembly reference tests: The fakes serve different connection lifetimes, and the reference tests cover different assemblies.

### WinMon.Tests

NUnit tests for the WPF app: views, main-window workflows, settings, updates, AI and the diagnostics harness. STA fixtures over real WPF windows. One large partial class, MainWindowWorkflowCharacterizationTests, spans about 70 files. Shared helpers are TestMainWindow, TestTree and TestDispatcher.

**Target:** net10.0-windows  
**Dependencies:** WinMon and its libraries, WinMon.AppExitHost, NUnit

#### A4-WT-1 · P2 · Dead fixture code left behind when the harness failure tests were removed

- **Location:** `tests/WinMon.Tests/DiagnosticTitleBarCharacterizationTests.cs:35`, `:30`; `tests/WinMon.Tests/DiagnosticActionDrawerCharacterizationTests.cs:92`; `tests/WinMon.Tests/DiagnosticActivityPanelCharacterizationTests.cs:89`; `tests/WinMon.Tests/DiagnosticServiceToolbarCharacterizationTests.cs:89`, `:108`; `tests/WinMon.Tests/DiagnosticUpdateFooterCharacterizationTests.cs:45`; `tests/WinMon.Tests/DiagnosticPositionRecoveryCharacterizationTests.cs:162`; `tests/WinMon.Tests/DiagnosticSearchCharacterizationTests.cs:92`, `:104`; `tests/WinMon.Tests/DiagnosticLanguageSettingsCharacterizationTests.cs:132`; `tests/WinMon.Tests/DiagnosticPinsFixtureCharacterizationTests.cs:63`; `tests/WinMon.Tests/DiagnosticMemoryDetailsCharacterizationTests.cs:35`; `tests/WinMon.Tests/DiagnosticAutoCaptureCharacterizationTests.cs:204`
- **Description:** Commit 1d545415 (WT-1) deleted the tests that injected faults into the smoke harness. The fixture members that served them stayed. TitleBarDiagnostic is never constructed. ForceProperty, Reject, Cleanup, Move, Verify and AssertRestored have no callers. Several optional parameters, such as mixed, output and captionMode, are never passed.
- **Why it is unnecessary:** Readers must work out fault-injection code that no test runs.
- **Recommendation:** Delete the uncalled members, the fields only they use (_cleanup, _windows, ObservedSizes), and the parameters nobody passes with their branches. Keep RunWithControlledRecoveryAsync and ObservedLanguages, which are used.
- **Benefit:** About 220 lines removed. TitleBar accounts for 71 of them (30-33 and 35-101); the other files give about 150.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The compiler reports any member that still has a caller.
- **Validation:** Searched every member name across tests, src and tools and read the call sites of names shared between fixtures. The bare scope.Run() calls in the charts and connections tests use other scope classes. The strongest counter-argument is that the helpers support future failure tests, but WT-1 removed those tests on purpose.

#### A4-WT-2 · P2 · Five remaining tests check only the smoke harness or an input the app cannot produce

- **Location:** `tests/WinMon.Tests/DiagnosticConnectionToolbarCharacterizationTests.cs:14`; `tests/WinMon.Tests/DiagnosticSnapshotContainmentCharacterizationTests.cs:74`; `tests/WinMon.Tests/DiagnosticTitleBarCharacterizationTests.cs:16`; `tests/WinMon.Tests/DiagnosticArchiveRecoveryCharacterizationTests.cs:24`; `tests/WinMon.Tests/DiagnosticProfileCharacterizationTests.cs:12`, `:73`
- **Description:** This is what is left of WT-1. The connection-toolbar test swaps the real layout for a made-up canvas and asserts that a harness check accepts it. The snapshot and title-bar tests do the same kind of check. The archive-recovery test repeats a step of the usage workflow test. The profile test covers durations of zero and minus one, but start-up clamps the duration to 10-3600 seconds.
- **Why it is unnecessary:** They test the test tool. Broader tests in the same class already run the same code against real views.
- **Recommendation:** Delete the first four tests and their private fixtures. Remove the zero and negative halves of the profile test. Keep the ReviewingSecondaryReadings test in the snapshot file, the archive assertion helpers, and the service and process toolbar tests.
- **Benefit:** About 340 lines: 154 for the connection toolbar file, 109 for the snapshot test, 15 for the title bar test, 35 for archive recovery and 25 for the profile. The dead title-bar class is counted in the dead-fixture finding.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Each removed check still runs through a named workflow test.
- **Validation:** Proof of cover: ConnectionsWorkflowDiagnosticPreservesReportsNavigationQualityPinsAndCopyEvent reaches the connections toolbar check. The design workflow test in DiagnosticDesignCharacterizationTests reaches AssertDesignSnapshotContained. The feature smoke mode calls ValidateTitleBar. UsageDiagnosticPreservesLedgerNavigationReportsAndArchiveScopes runs archive recovery and calls AssertArchiveRecoveryOutputs. The counter-argument is faster fault location, but the workflow tests fail with the same check's message.

#### A4-WT-3 · P2 · Private reflection remains well beyond the sites the last remediation recorded

- **Location:** `tests/WinMon.Tests/WindowExportCharacterizationTests.cs:15`; `tests/WinMon.Tests/DiagnosticUsageCharacterizationTests.cs:14`; `tests/WinMon.Tests/WindowRestartHandoffCharacterizationTests.cs:212`; `tests/WinMon.Tests/DiagnosticMemoryDetailsCharacterizationTests.cs:65`; `tests/WinMon.Tests/DiagnosticActionDrawerCharacterizationTests.cs:87`; `tests/WinMon.Tests/DiagnosticDiskWorkflowCharacterizationTests.cs:66`; `tests/WinMon.Tests/DiagnosticFeatureWorkflowCharacterizationTests.cs:75`; `tests/WinMon.Tests/DailyUsageRecordingCharacterizationTests.cs:24`; `tests/WinMon.Tests/WindowExportWorkflowCharacterizationTests.cs:386`; `tests/WinMon.Tests/ServicesViewTests.cs:702`
- **Description:** The WT-3 record names 34 ui.Field sites and four private-method calls as the remainder. About 45 other lookups by member name exist, including some 15 private WindowDiagnostics methods. Three targets are already reachable: ExportWrites and _diagnosticMode are internal, and HistoryClockOffset is public.
- **Why it is unnecessary:** WinMon grants InternalsVisibleTo to this project, and AGENTS.md asks for named internal members. A rename now breaks at run time instead of at build time.
- **Recommendation:** Use the three reachable members directly. Change the reflected WindowDiagnostics methods from private to internal and call them. Do the rest as each file is next edited. Leave reflection on framework members, such as the ContextMenuEventArgs constructor.
- **Benefit:** About 45 string lookups become compile-checked calls, at 3 to 6 lines saved each, so roughly 150 lines.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Only visibility changes in src, and the compiler checks every new call.
- **Validation:** Listed every NonPublic use in the project and checked the declaration of the three reachable targets. The recorded reason, that 15 more named members are needed, applies to the ui.Field sites and not to these. The counter-argument is wider visibility, but the diagnostics class is internal already.

#### A4-WT-4 · P2 · Seven main-window fixtures each carry their own watcher for modal dialogs

- **Location:** `tests/WinMon.Tests/WindowServiceActionCharacterizationTests.cs:104`; `tests/WinMon.Tests/WindowExportCharacterizationTests.cs:42`; `tests/WinMon.Tests/WindowExportWorkflowCharacterizationTests.cs:118`; `tests/WinMon.Tests/WindowUsageResetAndSamplingGuardCharacterizationTests.cs:198`; `tests/WinMon.Tests/WindowSettingsEntryCharacterizationTests.cs:71`; `tests/WinMon.Tests/WindowInfoCharacterizationTests.cs:34`; `tests/WinMon.Tests/UsageFileLocationCharacterizationTests.cs:89`
- **Description:** Each fixture records the open windows, reposts a Watch function at ApplicationIdle, collects the first failure, closes strays after a 10 second timer and cleans up in a finally block. Only the expected dialog type and the assertions differ. SnapshotCopyCharacterizationTests.WithNotice and SettingsSaveCharacterizationTests.WithNotice are a second, shorter pair of near copies.
- **Why it is unnecessary:** About 40 lines of fragile dispatcher code are repeated seven times. A fix to the timeout or clean-up must be made in each copy.
- **Recommendation:** Add one helper beside TestDispatcher, such as ModalWatch.Run(window, trigger, onWindow, afterTrigger). It returns the windows seen and throws the first failure. Move the seven fixtures to it. Give the WithNotice pair one shared version.
- **Benefit:** About 230 lines removed, and one place that decides how a stuck modal is closed.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Test code only. The parts that differ, such as WindowActionContext and the release of the export writer, fit in the callbacks.
- **Validation:** Read all seven bodies and both WithNotice methods side by side. The hook-based guards in CaptureMenu, NormalShutdown and SessionEnd are a different design and are left out. The last two are in the shutdown setup finding.

#### A4-WT-5 · P3 · Seventeen artifact-directory test parameters that nothing sets

- **Location:** `tests/WinMon.Tests/DiagnosticActionDrawerCharacterizationTests.cs:32`; `tests/WinMon.Tests/DiagnosticActivityPanelCharacterizationTests.cs:48`; `tests/WinMon.Tests/DiagnosticAutoCaptureCharacterizationTests.cs:119`; `tests/WinMon.Tests/DiagnosticChartsWorkflowCharacterizationTests.cs:126`; `tests/WinMon.Tests/DiagnosticConnectionsWorkflowCharacterizationTests.cs:161`; `tests/WinMon.Tests/DiagnosticDesignCharacterizationTests.cs:119`; `tests/WinMon.Tests/DiagnosticFeatureWorkflowCharacterizationTests.cs:29`; `tests/WinMon.Tests/DiagnosticLanguageSettingsCharacterizationTests.cs:47`; `tests/WinMon.Tests/DiagnosticPinsFixtureCharacterizationTests.cs:48`; `tests/WinMon.Tests/DiagnosticPositionRecoveryCharacterizationTests.cs:198`; `tests/WinMon.Tests/DiagnosticSearchCharacterizationTests.cs:127`; `tests/WinMon.Tests/DiagnosticServicesWorkflowCharacterizationTests.cs:126`; `tests/WinMon.Tests/DiagnosticTooltipCharacterizationTests.cs:46`; `tests/WinMon.Tests/DiagnosticUpdateFooterCharacterizationTests.cs:124`; `tests/WinMon.Tests/DiagnosticUsageCharacterizationTests.cs:85`; `tests/WinMon.Tests/ProcessPropertiesReadCharacterizationTests.cs:327`; `tests/WinMon.Tests/WindowUsageResetAndSamplingGuardCharacterizationTests.cs:264`
- **Description:** Each site reads its own NUnit parameter and copies PNGs to that folder when it is set. No script, run-settings file, workflow or document sets or mentions any of them.
- **Why it is unnecessary:** The copy code is repeated in 17 places and never runs in a normal or CI test run.
- **Recommendation:** Delete the parameters and their copy blocks. Verify.ps1 -Smoke already writes these screens as PNGs for review.
- **Benefit:** About 110 lines removed: roughly 7 lines at each of 15 sites, plus two larger render helpers of 14 to 16 lines, less the lines that stay.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The blocks do nothing unless a parameter is passed by hand.
- **Validation:** Searched the whole repository, including tools, docs, packaging and .github, for ArtifactDirectory, TestRunParameters and TestContext.Parameters. Only the test files match. A developer could pass one by hand, but nothing tells them the names exist.

#### A4-WT-6 · P3 · Keyboard tests repeat every case on four tabs although the shortcuts ignore the tab

- **Location:** `tests/WinMon.Tests/WindowKeyboardCharacterizationTests.cs:789`, `:537`, `:516`, `:561`, `:584`, `:606`, `:708`, `:739`, `:763`, `:903`, `:928`, `:969`; `src/WinMon/MainWindow.xaml.cs:1263`
- **Description:** Twelve tests take the tab as a parameter and multiply it with other switches. All tabs share one search box. The key handler looks at the tab only to see whether a Connections drop-down is open.
- **Why it is unnecessary:** The four tab values follow the same path, so three of every four cases add no coverage.
- **Recommendation:** Run each test on one tab, and keep Connections for the drop-down test. Keep all four tabs on one Ctrl+F case if a guard against per-tab search boxes is wanted.
- **Benefit:** 96 cases taking about 15.7 s become 24 cases taking about 3.9 s, which saves about 11.7 s per run.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The remaining cases still cover every branch of the handler.
- **Validation:** Read HandleWindowKeyDown and the whole fixture, and took timings from artifacts/verify/freeze-tests. ActivityTabsApplyAndClearTheSameSearchQuery covers search on each tab. The counter-argument is that focus could differ by tab, but there is only one search box to focus.

#### A4-WT-7 · P3 · Tests pin NullReferenceException for nulls that the types forbid

- **Location:** `tests/WinMon.Tests/SnapshotTextCharacterizationTests.cs:266`; `tests/WinMon.Tests/ServiceDisplayRowCharacterizationTests.cs:340`, `:368`; `tests/WinMon.Tests/ProcessesUpdateCharacterizationTests.cs:666`; `tests/WinMon.Tests/ProcessRowUpdateCharacterizationTests.cs:308`, `:331`; `tests/WinMon.Tests/ProcessRowExampleIconCharacterizationTests.cs:137`
- **Description:** These tests pass null! to non-nullable parameters. They assert a NullReferenceException and, in most cases, which properties had been set before it.
- **Why it is unnecessary:** They freeze the order of assignments inside a method for input the compiler already rejects. A harmless reorder fails them.
- **Recommendation:** Delete them. Keep the null tests whose parameter is nullable, such as MissingServiceChildFailsAfterIdentityAndExpansionLabelBeforeDetailOrNotifications.
- **Benefit:** About 150 lines and 11 cases removed: five in SnapshotText and one in each of the other six tests.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. No supported behaviour loses a test.
- **Validation:** Read each listed test and confirmed that WinMon.csproj enables nullable reference types and that warnings are errors. No covering test is named because the behaviour is an accident, not a contract. The counter-argument is that they show no partial update, but several assert that a partial update does happen.

#### A4-WT-8 · P3 · The normal-shutdown and session-end fixtures copy the same setup

- **Location:** `tests/WinMon.Tests/NormalShutdownCharacterizationTests.cs:54`, `:90`; `tests/WinMon.Tests/SessionEndCharacterizationTests.cs:64`, `:100`, `:56`
- **Description:** Both fixtures hold the same 35-line LoadWithoutSampling, the same CurrentSample, and near-identical set-up and tear-down. CloseOwnedWindow also repeats the unload loop in TestMainWindow.Dispose.
- **Why it is unnecessary:** A change to window start-up has to be made in both copies.
- **Recommendation:** Move the shared members into one abstract base fixture, and reuse the TestMainWindow unload code.
- **Benefit:** About 65 to 70 lines removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The bodies are the same, so the tests run the same steps.
- **Validation:** Compared both LoadWithoutSampling bodies line by line. The counter-argument is that shutdown fixtures should stand alone, but they already depend on shared helpers.

#### A4-WT-9 · P3 · Hand-written wait loops and tree walkers have come back beside the shared helpers

- **Location:** `tests/WinMon.Tests/ReliabilityViewTests.cs:112`; `tests/WinMon.Tests/SettingsClearHistoryCharacterizationTests.cs:144`; `tests/WinMon.Tests/CaptureObservationCharacterizationTests.cs:68`; `tests/WinMon.Tests/CaptureMenuCharacterizationTests.cs:64`; `tests/WinMon.Tests/AskAiNextStepTests.cs:166`; `tests/WinMon.Tests/ProcessActionBarTests.cs:97`
- **Description:** WT-5 and WT-6 are marked fixed, but these copies remain or are new. ReliabilityViewTests.WaitUntil was added after the remediation. The Until loop in the clear-history tests has no timeout. The two Buttons methods repeat TestTree.Visual and TestTree.Logical.
- **Why it is unnecessary:** TestDispatcher.PumpUntil and TestTree already do this work, and a loop without a timeout can hang the whole run.
- **Recommendation:** Call TestDispatcher.PumpUntil and TestTree. In the clear-history tests, wait for _failure or completion so that failures still stop the wait.
- **Benefit:** About 95 lines removed, and one possible hang gone.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The helpers have the same behaviour plus a timeout.
- **Validation:** Read each loop beside the shared helper. ReliabilityViewTests dates from commit 02ffe01e. Loops without a dispatcher or inside async flows, such as those in CpuTemperatureClientTests and the tool-window tests, are left out because PumpUntil does not fit them.

#### A4-WT-10 · P3 · Unused benchmark members on two prepared fixtures

- **Location:** `tests/WinMon.Tests/PreparedGaugeDetails.cs:83`, `:94`, `:99`; `tests/WinMon.Tests/PreparedStressChart.cs:70`, `:77`, `:82`
- **Description:** Matrix and LoadedAppPath have no callers in either file. Fingerprint is used only inside its own file.
- **Why it is unnecessary:** They were written for a benchmark that does not exist in the repository.
- **Recommendation:** Delete Matrix and LoadedAppPath, then Fingerprint and the case list that only Matrix reads.
- **Benefit:** About 45 lines removed: 25 in PreparedGaugeDetails and 20 in PreparedStressChart.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The compiler reports any remaining use.
- **Validation:** Searched src, tests and tools for each name and for both class names. tools/WinMon.Performance does not use them. A one-off benchmark could have used them, but none is documented.

#### A4-WT-11 · P3 · Three tests repeat cases that another fixture already checks

- **Location:** `tests/WinMon.Tests/UpdateHelperTests.cs:423`, `:390`; `tests/WinMon.Tests/SettingsLayoutTests.cs:1363`, `:1242`; `tests/WinMon.Tests/SettingsSaveCharacterizationTests.cs:661`, `:595`; `tests/WinMon.Tests/SnapshotTextTests.cs:110`; `tests/WinMon.Tests/SnapshotTextCharacterizationTests.cs:255`
- **Description:** SuccessJournalFailureNeverRollsBackAHealthyReplacement is covered by HealthyReplacementJournalRetryBoundaryPreservesSuccessAndRecoveryFiles. ProcessNetworkMonitoring_BusySaveDisablesAndRestoresNavigation is covered by BusySaveRejectsConcurrentCallsAndCloseCancelsTheChangeBeforeARetry. Format_UsesLocalDecimalSeparatorWithoutThousandsSeparators is covered by ProcessNumbersFollowTheCurrentCultureWithUnchangedColumnOrder. A fourth test, ProcessNetworkMonitoring_EnableFailureDoesNotAcceptOrPersistThePreference, is nearly covered by RejectedNetworkChangesDoNotPublishSettingsAndRestoreControls.
- **Why it is unnecessary:** The older tests stayed when the wider characterization tests were added.
- **Recommendation:** Delete the first three. For the fourth, add the SetupUnavailable result state as a case of RejectedNetworkChanges, then delete it.
- **Benefit:** About 110 lines and several window openings removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The covering tests make the same assertions and more, except for the one state that the fix moves first.
- **Validation:** Compared the bodies. The update cases use failure counts 5 and 2. The wider test covers 0, 1, 4, 5 and 6 with two exception types, on both sides of the same retry limit. The busy-save test asserts that navigation is disabled and then enabled. Both de-DE tests check the CPU, memory and I/O columns.

#### A4-WT-12 · P3 · More tests pin failures for inputs that the app cannot produce

- **Location:** `tests/WinMon.Tests/ConnectionRowLabelsCharacterizationTests.cs:291`; `tests/WinMon.Tests/ProcessGraphBoundaryCharacterizationTests.cs:51`, `:52`; `tests/WinMon.Tests/UpdateLauncherCharacterizationTests.cs:22`; `tests/WinMon.Tests/CaptureObservationCharacterizationTests.cs:164`; `tests/WinMon.Tests/ServiceDisplayRowCharacterizationTests.cs:387`; `tests/WinMon.Tests/PreferencesApplyCharacterizationTests.cs:312`; `tests/WinMon.Tests/UpdateRestartIdentityTests.cs:272`
- **Description:** These are further cases of the NullReferenceException finding above. The connection-row test passes a group with no process and no endpoints, which the app never builds. The graph, launcher and capture tests pass null! to non-nullable parameters. Three more pass a service group with no services, null preferences, and a null restart token.
- **Why it is unnecessary:** They fix the exception type of a programming error and the order of assignments before it. A harmless refactor fails them, and no user can see the result.
- **Recommendation:** Delete the connection-row, capture-null, empty-group, null-preferences and null-token tests, the two graph assertions and the null case of the launcher test. Keep the empty-rows assertion, the foreign-transaction case and the Store branch.
- **Benefit:** About 115 lines removed and freer refactoring.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. No reachable behaviour loses its test.
- **Validation:** ConnectionQuery builds groups only from endpoints or owners, and the placeholder row in ConnectionsView has a saved process. ServiceTree builds every group from at least one service, and process arguments are never null. Checked the callers of the others. No test here checks recovery after the exception. Tests that do, or that use the null as a set-up step, are listed under rejected.

#### A4-WT-13 · P3 · A test keeps a sparkline that paints nothing

- **Location:** `tests/WinMon.Tests/CpuTraceCharacterizationTests.cs:241`; `src/WinMon/Controls/CpuGraph.cs:1353`
- **Description:** CompactSamplesCollapsedIntoOneBinRetainTheExistingMissingStrokeBehavior asserts that a small graph draws no pixels when all its samples fall in one 2-pixel bin. DrawSegment draws a dot for one point, but it checks the count before binning, so the binned single point becomes an empty stroke.
- **Why it is unnecessary:** The test keeps an accident, as its name says. A graph 100 pixels wide draws the same samples, and one 101 pixels wide draws none.
- **Recommendation:** In DrawSegment, draw the dot when binning leaves one point. Change the test to expect it. If the blank is acceptable, delete the test.
- **Benefit:** New sparklines show their first readings, and the test describes wanted behaviour.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. It adds a dot only where nothing is drawn now.
- **Validation:** Read DrawSegment and Bin, and the neighbouring test that expects a dot for a single reading. The source line belongs to WinMon and is listed only because the test depends on it.

#### A4-WT-14 · P3 · Ask AI fixtures repeat the same tool-call, preview-wait and provider set-up

- **Location:** `tests/WinMon.Tests/AiProcessReadsTests.cs:13`; `tests/WinMon.Tests/AiAppPortsTests.cs:100`; `tests/WinMon.Tests/AiCaptureRulesTests.cs:66`; `tests/WinMon.Tests/AiDiagnosticSkillsTests.cs:48`; `tests/WinMon.Tests/AiHistorySkillTests.cs:404`; `tests/WinMon.Tests/AiProcessSignaturesTests.cs:60`; `tests/WinMon.Tests/AiSystemEventsTests.cs:66`; `tests/WinMon.Tests/AiAppCrashesTests.cs:176`; `tests/WinMon.Tests/AiCapacitySkillsTests.cs:56`; `tests/WinMon.Tests/AiSavedIncidentTests.cs:94`; `tests/WinMon.Tests/AskAiApprovalTimeoutTests.cs:165`; `tests/WinMon.Tests/AskAiChartTests.cs:111`
- **Description:** Ten fixtures wrap JSON in the same Claude tool_use block, although AiProcessReadsTests has a Call helper for it. Six tests watch the reading preview through a DependencyPropertyDescriptor and about ten lines of set-up, where AskAiMultiStepTests uses one TestDispatcher.PumpUntil line. Ollama fixture preferences are written out 17 times beside ChartProvider, and the last-message prompt is extracted by hand 13 times.
- **Why it is unnecessary:** A change to the tool block or the provider settings touches many files.
- **Recommendation:** Move Call, ChartProvider and a LastPrompt helper to one internal static AiFixtures class, and use them. Replace the six visibility watchers with PumpUntil.
- **Benefit:** About 200 lines removed.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Test code only, and the helpers already exist in some fixtures.
- **Validation:** Read every Ai* and AskAi* fixture fully, except AiText. The existing wait-loop finding does not list these sites. AiDiskLatencyRangeTests and AiTemperatureRangeTests are also near copies and could share one parameterised fixture, but they cover different metrics, so no case is redundant.

#### A4-WT-15 · P3 · Ten fixtures copy the code that adds and removes application resources

- **Location:** `tests/WinMon.Tests/SettingsShortcutCharacterizationTests.cs:35`; `tests/WinMon.Tests/ConnectionRowsCharacterizationTests.cs:31`; `tests/WinMon.Tests/PriorityEligibilityCharacterizationTests.cs:82`; `tests/WinMon.Tests/ProcessActionDispatchCharacterizationTests.cs:37`; `tests/WinMon.Tests/ProcessesUpdateCharacterizationTests.cs:34`; `tests/WinMon.Tests/ServicePinRoutingCharacterizationTests.cs:30`; `tests/WinMon.Tests/SettingsClearHistoryCharacterizationTests.cs:43`; `tests/WinMon.Tests/SettingsSaveCharacterizationTests.cs:116`; `tests/WinMon.Tests/UsageFileLocationCharacterizationTests.cs:35`; `tests/WinMon.Tests/SettingsLayoutTests.cs:1414`
- **Description:** Each fixture makes sure an Application exists, adds missing brushes or styles, remembers the keys and removes them in TearDown.
- **Why it is unnecessary:** The same 15 to 20 lines appear ten times with small differences in the keys.
- **Recommendation:** Add one disposable TestResources helper that takes the keys and values, and dispose of it in TearDown.
- **Benefit:** About 120 lines removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Test code only. The helper keeps the add-if-missing and remove-only-what-was-added rules.
- **Validation:** Listed every place that adds to such a list and read the set-up and tear-down of each.

**Considered and rejected**

- Settings round trips in FrozenAppTests, AlertOnlyRulesTests and PreferenceStoreTests: Each covers different fields.
- Large fixtures such as MetricDetails, SettingsSave, UpdateTests, ServicesView and WindowExportWorkflow: Now read fully. Two tests in SettingsLayoutTests and one in UpdateHelperTests repeat other tests and are reported. The other cases are distinct.
- NetworkMonitoringController, CpuTemperatureClient and ConnectionsView tests: Read fully. Their cases are distinct.
- ServiceDisplayRowCharacterizationTests:315 and UsageFileLocationCharacterizationTests:157 null cases: The first guards a path that two callers in ServicesView can take. The second is a set-up step in a test that checks later behaviour.
- Null optional delegates in ProcessActionMenuCharacterizationTests: A menu bar without those actions is a real state, and the tests check which menu items appear.
- SettingsServiceRemoval tests for the network and CPU services: The two services have separate code paths, and the CPU set is already the smaller one.

### tests/Shared (linked sources)

Test sources compiled into more than one test project. Plain C# files linked by the test projects, some as abstract fixtures that each project derives from.

**Target:** Same as the projects that link them  
**Dependencies:** NUnit and the linking project's references

#### A4-SH-1 · P3 · Tool update installs are tested twice, with two fake releases

- **Location:** `tests/Shared/ToolUpdateTests.cs:99`, `:181`, `:243`, `:268`; `tests/Shared/ToolInstallationDetectionTestsBase.cs:132`, `:133`, `:136`
- **Description:** Install_InstalledCopy_VerifiesAndLaunchesMatchingInstaller and Install_PortableCopy_VerifiesMatchingArchiveWithoutLaunchingInstaller repeat the started and portable cases of VerifiedInertPayloadsPreserveRetentionAndFakeLauncherCleanup. Each file also builds its own signed manifest and release reply.
- **Why it is unnecessary:** Both files are compiled into two test projects, so each copy runs twice.
- **Recommendation:** Add the portable output-text assertion to the wider test, then delete the two install tests. Let the remaining ToolUpdateTests use the same release builder as Probe.Run.
- **Benefit:** About 100 lines removed from the linked source.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The wider test checks the launch, the file name and the exact bytes kept.
- **Validation:** Compared all assertions. The portable output text is the only one missing from the wider test. The two SetupTrace classes in the setup fixtures have different contents and are not worth merging.

#### A4-SH-2 · P3 · A test keeps signed hashes that end in a line feed

- **Location:** `tests/Shared/UpdateManifestCharacterizationTests.cs:293`; `src/WinMon/Updates/UpdateManifest.cs:51`
- **Description:** SignedHashesWithFinalLineFeedRetainTheirExistingAcceptance asserts that validation accepts a hash followed by a line feed. The cause is that $ in the pattern also matches before a final line feed.
- **Why it is unnecessary:** The test keeps a quirk of the pattern. VerifyFileAsync can never match such a hash, so accepting it only delays the error until after a download.
- **Recommendation:** End the pattern with \z and move the two cases to the rejected values. If the source stays as it is, delete the test.
- **Benefit:** About 12 lines removed and an earlier, clearer error.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Release manifests are produced by the packaging script without a line feed, and a file with one fails now as well.
- **Validation:** Read the pattern, VerifyFileAsync and both callers. The source line belongs to WinMon and is listed only because the test depends on it.

**Considered and rejected**

- Hardware label tests run in two projects: Each project compiles its own copy of the linked source, and the tests take almost no time.
- 132 network setup reply cases run in two projects: NetworkSetupBroker is compiled into both apps. The cases take almost no time, and only the oversized-frame case overlaps another project.
- The two SetupTrace classes: They record different things.

### WinMon.Cli.Tests

NUnit tests for the wm command-line tool. In-process tests of commands, views and settings, with golden hashes for the interactive view, plus linked sources from tests/Shared.

**Target:** net10.0-windows  
**Dependencies:** WinMon.Cli, NUnit

#### A4-CT-1 · P3 · Spectre console and single-frame source set-up is copied across eleven files

- **Location:** `tests/WinMon.Cli.Tests/FullInteractiveTests.cs:249`; `tests/WinMon.Cli.Tests/ConnectionsTabTests.cs:24`; `tests/WinMon.Cli.Tests/HardwareCommandTests.cs:108`; `tests/WinMon.Cli.Tests/InteractiveCancellationTests.cs:14`; `tests/WinMon.Cli.Tests/InteractiveLoopCharacterizationTests.cs:111`; `tests/WinMon.Cli.Tests/InteractiveTests.cs:107`; `tests/WinMon.Cli.Tests/PreparedInteractiveView.cs:206`; `tests/WinMon.Cli.Tests/SnapshotProcessTableCharacterizationTests.cs:139`; `tests/WinMon.Cli.Tests/TerminalChartTests.cs:46`; `tests/WinMon.Cli.Tests/TerminalColorTests.cs:77`; `tests/WinMon.Cli.Tests/TerminalSummaryCharacterizationTests.cs:36`; `tests/WinMon.Cli.Tests/ActivityCommandTests.cs:11`; `tests/WinMon.Cli.Tests/ActivityRenderCharacterizationTests.cs:222`; `tests/WinMon.Cli.Tests/CliSettingsTests.cs:736`; `tests/WinMon.Cli.Tests/SnapshotTests.cs:172`
- **Description:** AnsiConsole.Create appears 18 times with nearly the same settings: a string writer, fixed ANSI and colour support, and a width and height. Four files also have their own IFrameSource that returns one prepared frame.
- **Why it is unnecessary:** A new Spectre setting or a change to IFrameSource must be repeated in each file.
- **Recommendation:** Add one TestConsole.Create(writer, width, height, ansi, colors) helper and one SingleFrameSource. Leave the sources that change frames or block.
- **Benefit:** About 110 lines removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Test code only, and the golden hashes would show any difference.
- **Validation:** Read all files in the project and listed every call.

#### A4-CT-2 · P3 · A saved-sort test repeats two WatchState cases

- **Location:** `tests/WinMon.Cli.Tests/CliSettingsTests.cs:267`; `tests/WinMon.Cli.Tests/WatchStateCharacterizationTests.cs:178`
- **Description:** ExplicitFiniteTopTakesPrecedenceOverSavedServiceNameSort saves the same settings as ServiceTreeSortKeepsExplicitSortAndTopPrecedence and checks the same top value and sort.
- **Why it is unnecessary:** The wider test also checks the exit code and that the settings file does not change.
- **Recommendation:** Delete the CliSettingsTests case.
- **Benefit:** About 25 lines removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The remaining test has the same inputs.
- **Validation:** Compared the saved values, arguments and assertions of both tests.

**Considered and rejected**

- Golden fixtures for the interactive view and input: Every case is used, and the whole project takes 5.4 s.
- Two installer registration fixtures: Their test names and behaviours do not overlap.

### WinMon.Mcp.Tests

NUnit tests for the MCP server's tools, queries and stdio protocol. In-process query tests over fake sources, stdio tests over the real server, and one explicit performance measurement.

**Target:** net10.0-windows  
**Dependencies:** WinMon.Mcp, NUnit

#### A4-MT-1 · P2 · Benchmark entry points that nothing calls

- **Location:** `tests/WinMon.Mcp.Tests/ConnectionQueryCharacterizationTests.cs:324`; `tests/WinMon.Mcp.Tests/PerformanceHistoryCharacterizationTests.cs:314`; `tests/WinMon.Mcp.Tests/ProcessQueryCharacterizationTests.cs:359`; `tests/WinMon.Mcp.Tests/ServiceQueryCharacterizationTests.cs:285`; `tests/WinMon.Mcp.Tests/TrafficQueryCharacterizationTests.cs:327`, `:361`; `tests/WinMon.Mcp.Tests/UsageHistoryCharacterizationTests.cs:311`; `tests/WinMon.Mcp.Tests/ResponseBudgetCharacterizationTests.cs:331`, `:342`; `tests/WinMon.Mcp.Tests/PerformanceSamplingCharacterizationTests.cs:263`; `tests/WinMon.Mcp.Tests/QueryHarness.cs:14`
- **Description:** Seven fixtures have a CreateBenchmarkRequest method, and others have BenchmarkRequest, Fingerprint and ProbeIrreducible. No project calls them. QueryHarness.SystemTimers exists only for them.
- **Why it is unnecessary:** They build a second set of scenarios that must keep compiling as the queries change, but they never run.
- **Recommendation:** Delete the methods and the SystemTimers switch. Keep PerformanceMeasurement, which is an explicit, documented measurement.
- **Benefit:** About 225 lines removed: 28 + 28 + 25 + 45 + 48 + 8 + 19 + 20, plus the harness switch.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Nothing runs them, and the compiler reports any remaining use.
- **Validation:** Searched src, tests, tools and packaging for every name. No InternalsVisibleTo lets another project reach them, and no benchmark project references this one. An unpublished local benchmark might use them, but the documented method is PerformanceMeasurement.

#### A4-MT-2 · P3 · Two performance fixtures keep private copies of the query harness

- **Location:** `tests/WinMon.Mcp.Tests/PerformanceHistoryCharacterizationTests.cs:340`, `:366`, `:385`; `tests/WinMon.Mcp.Tests/PerformanceSamplingCharacterizationTests.cs:282`, `:313`, `:332`; `tests/WinMon.Mcp.Tests/QueryHarness.cs:9`, `:53`, `:67`; `tests/WinMon.Mcp.Tests/CrashToolsTests.cs:185`; `tests/WinMon.Mcp.Tests/DiagnosticToolsTests.cs:56`
- **Description:** Both fixtures define their own Clock, Source and Harness, which do the work of QueryClock, QueuedSource and QueryHarness. Twenty-five tests also write out the throwing SamplingOwner that QueryHarness.GuardedOwner returns, and five files have the same Json(CallToolResult) helper.
- **Why it is unnecessary:** QueryHarness was added to end this copying, and these fixtures were left behind.
- **Recommendation:** Move both fixtures to QueryHarness, with a small hook for the sampling timers. Use GuardedOwner, and move Json to one shared helper.
- **Benefit:** About 170 lines removed.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. Test code only. The timer hook is the one new part.
- **Validation:** Read the three harnesses side by side. PerformanceSampling waits on 4 and 6 second timers that QueryClock does not expose yet.

#### A4-MT-3 · P3 · Archive and size-limit tests repeat the characterization cases

- **Location:** `tests/WinMon.Mcp.Tests/UsageArchiveToolsTests.cs:76`, `:129`; `tests/WinMon.Mcp.Tests/UsageHistoryCharacterizationTests.cs:32`; `tests/WinMon.Mcp.Tests/ActivityToolsTests.cs:226`; `tests/WinMon.Mcp.Tests/ResponseBudgetCharacterizationTests.cs:50`, `:62`
- **Description:** RejectsInvalidDatesBeforeReading and the option checks in ValidatesOptionsHonorsCancellationAndBoundsResponses repeat InvalidArchiveRequestsNeverReadEvenWhenCancelled. LargeUsageAndHistoryResponsesRespectWireBudget repeats the usage and history shapes of the two response-budget tests.
- **Why it is unnecessary:** The older tests stayed when the characterization fixtures were added.
- **Recommendation:** Delete RejectsInvalidDatesBeforeReading and LargeUsageAndHistoryResponsesRespectWireBudget. Reduce ValidatesOptions to its cancellation check and its forward-slash path values.
- **Benefit:** About 90 lines removed.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The covering tests check the same inputs, size limit, truncation flag and newest points.
- **Validation:** Matched each case by name to its covering case: reversed dates, more than 36 days, bad first and last format, and the last date out of range.

#### A4-MT-4 · P3 · Hardware projection tests pin exceptions for nulls that the types forbid

- **Location:** `tests/WinMon.Mcp.Tests/HardwareProjectionCharacterizationTests.cs:432`, `:439`, `:297`
- **Description:** AllSectionProjectionPrecedesOriginalCollectionClipping uses a null section and a list whose Count throws to fix the order of two passes. NullRequiredCollectionsRetainTheirOriginalArgumentException checks in eight cases that LINQ names its parameter source.
- **Why it is unnecessary:** Neither input can occur. HardwareProjection.Safe has one caller, which passes an inventory built in the same process, and the collections are not nullable. The order of the passes does not change any response.
- **Recommendation:** Delete both tests, the NullCollections source and the CountFailureDisks class. Keep MissingOptionalDriveLettersRemainMissing, because that field is nullable.
- **Benefit:** About 50 lines and nine cases removed, and the two passes can be merged.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. No reachable behaviour loses its test.
- **Validation:** Read Responses.cs and the HardwareInventorySnapshot records, and searched for other callers. Neither test checks recovery.

**Considered and rejected**

- PerformanceMeasurement: It is explicit and documented in docs/PERFORMANCE-HISTORY.md.
- Process id, token and lifetime-domain cases repeated for each tool: Each tool binds and validates its own arguments. No shared validator was found that would make the cases redundant.
- MeasureUsagePublication: It is documented in docs/PERFORMANCE-HISTORY.md and named in tools/TestResults.ps1.

### WinMon.NetworkService.Tests

Tests the ETW network service, its pipe server and its host. NUnit fixtures around a scripted collector runtime and clock.

**Target:** net10.0-windows; Store build net10.0-windows10.0.17763.0  
**Dependencies:** WinMon.NetworkService, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-NST-1 · P3 · Clock calibration tests repeat the boundary fixture

- **Location:** `tests/WinMon.NetworkService.Tests/ProcessOwnerProbeTests.cs:36`, `:58`; `tests/WinMon.NetworkService.Tests/CollectorCalibrationBoundaryTests.cs:16`
- **Description:** Two tests in ProcessOwnerProbeTests check EtwNetworkCollector.IsClockCalibrationValid. CollectorCalibrationBoundaryTests checks the same method at exact tick boundaries.
- **Why it is unnecessary:** The tests are in the wrong fixture and add no boundary.
- **Recommendation:** Delete both ClockCalibrationGuard tests from ProcessOwnerProbeTests.
- **Benefit:** Removes about 34 lines and 5 test cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The boundary fixture covers each accepted and rejected range.
- **Validation:** The one-argument form is covered by OmittedUpperTimestampUsesTheFirstTimestamp, which checks the upper limit. The lower and upper limits with a bracket are covered by UtcMustStayInside. The reversed bracket is covered by InvalidFrequencyOrReversedTimestampsRejectCalibration(1000, 11000, 10999). Counter-argument: the old cases use a frequency of 10,000 instead of 1,000. No case depends on that value.

#### A4-NST-2 · P3 · Four older ledger and probe tests are covered by characterization tests

- **Location:** `tests/WinMon.NetworkService.Tests/NetworkTrafficLedgerTests.cs:169`, `:203`, `:326`; `tests/WinMon.NetworkService.Tests/CollectorFailureTests.cs:12`; `tests/WinMon.NetworkService.Tests/LedgerSnapshotCharacterizationTests.cs:122`, `:86`; `tests/WinMon.NetworkService.Tests/CollectorOwnershipCharacterizationTests.cs:85`
- **Description:** Three NetworkTrafficLedgerTests methods and one CollectorFailureTests method check behaviour that a later characterization test checks with the same or tighter assertions.
- **Why it is unnecessary:** A change to one rule needs edits in two fixtures, and the older test adds no case.
- **Recommendation:** Delete the four older tests.
- **Benefit:** Removes about 58 lines and 4 test cases.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Each deleted test has a named test that covers the same code path.
- **Validation:** RowsAndFlowsUseLifetimeThenOrdinalEndpointOrder registers a process and a flow for another owner and checks the exact process and flow lists, so it covers both filter tests. LossRecoveryIncludes checks quality and rates one tick before, at and after the point where the loss leaves the window. MissingLedgerRejectsWithoutCallingTheProbe checks the same null-ledger branch for observed and unobserved traffic. Counter-argument: UnreadableProcessProbe is named for a failed probe. Its collector has no ledger, so ResolveAndRegister never calls the probe. FailedOwnerProbeMarksOnlyObservedUnretainedTraffic covers the real probe failure.

#### A4-NST-3 · P3 · Three pipe tests rebuild the server scope that the fixture already has

- **Location:** `tests/WinMon.NetworkService.Tests/NetworkPipeTests.cs:97`, `:181`, `:325`; `tests/WinMon.NetworkService.Tests/NetworkPipeSecurityTests.cs:344`, `:245`
- **Description:** Three tests create the pipe name, server, stop token and shutdown block by hand, and write each request and response pair in full. ServerScope and ExchangeAsync in the same partial class already do this.
- **Why it is unnecessary:** The copied setup hides what each test checks, and a change to server startup or shutdown needs several edits.
- **Recommendation:** Use ServerScope, ConnectAsync, ExchangeAsync and CurrentSid in the three tests. Pass the existing callbacks and clock to ServerScope.
- **Benefit:** Removes about 65 lines and keeps every test case.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test setup changes. The assertions stay.
- **Validation:** ServerScope uses the same two-argument subscribe constructor as the three tests and accepts the read callback and the clock. ExchangeAsync sends protocol version 1, which is NetworkServiceProtocol.Version. Counter-argument: other tests in the file also build a server by hand. Those need the all-processes callback or a custom createPipe function, which ServerScope does not offer, so they stay as they are.

**Considered and rejected**

- Reflection on protected ServiceBase overrides: OnStart, OnStop, OnShutdown and OnPowerEvent are framework overrides and cannot be made internal. WinMon.SensorService.Tests has the same case.
- Merge CollectorTestClock with ManualClock: They are in different projects, and the collector clock adds scripted timestamps and a read log.
- Delete CollectorOwnershipIntegrationTests cases that match the fake probe tests: They run the same boundaries against the real Windows process probe.

### WinMon.NetworkSetup.Tests

Tests the elevated setup helper and the shared setup code. NUnit fixtures. Some files are linked into the sensor and collection setup tests.

**Target:** net10.0-windows, x64  
**Dependencies:** WinMon.NetworkSetup, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-NUT-1 · P3 · Six file and registry tests run in the Unit scope

- **Location:** `tests/WinMon.NetworkSetup.Tests/InstallRollbackTests.cs:6`; `tests/WinMon.NetworkSetup.Tests/ServiceSetupBatchTests.cs:13`; `tests/WinMon.NetworkSetup.Tests/SetupTransactionTests.cs:206`, `:91`
- **Description:** All three InstallRollbackTests and two other tests move or create real folders. One test writes a key under HKCU. None has the Integration category.
- **Why it is unnecessary:** docs/DEVELOPMENT.md puts file persistence and transactions in Integration.
- **Recommendation:** Add [Category("Integration")] to the InstallRollbackTests class and to the three other tests.
- **Benefit:** Four added lines correct the scope of six tests.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The full run still includes all six tests.
- **Validation:** The bodies were read. Every InstallRollbackTests test uses the InstallPaths fixture, which creates a temp tree. SetupLeaseTests only builds a path to a folder it never creates, so it is not included.

#### A4-NUT-2 · P3 · Four older archive extraction tests repeat the characterization fixture

- **Location:** `tests/WinMon.NetworkSetup.Tests/PackageExtractionTests.cs:14`, `:42`, `:58`, `:75`; `tests/WinMon.NetworkSetup.Tests/ArchiveExtractionCharacterizationTests.cs:48`
- **Description:** Four extraction tests check behaviour that ArchiveExtractionCharacterizationTests checks with exact messages and exact file lists.
- **Why it is unnecessary:** Both fixtures keep their own archive builder and extraction helper. Both are also linked into WinMon.SensorSetup.Tests, so each copy runs twice.
- **Recommendation:** Delete the four tests, ProvisionedNames, Archive and Extract. Keep ValidateEntryName_RejectsUnsafeOrAliasedPaths.
- **Benefit:** Removes about 105 of 129 lines and 6 cases in each of two projects.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. A named test covers each deleted one.
- **Validation:** Pairs in order: SetupOwnedRootNamesAreRejectedCaseInsensitivelyBeforeCreatingAFile; CaseAndSeparatorCollisionsRetainTheFirstPayloadAndNeverCreateTheSecond; CopyPreservesEveryByteAcrossBufferBoundariesAndLeavesTheArchiveOpen for the last two. Counter-argument: the older name test puts the service first and the bad name second. The setup-owned check runs per entry, so the position does not matter. The file lists of the last test come from the same creation callbacks.

#### A4-NUT-3 · P3 · Service descriptor and security checks are written twice

- **Location:** `tests/WinMon.NetworkSetup.Tests/SetupTransactionTests.cs:360`, `:377`; `tests/WinMon.NetworkSetup.Tests/NativeServiceTests.cs:49`, `:69`
- **Description:** Two SetupTransactionTests methods test NativeService.Descriptor and NativeService.ValidateSecurity. NativeServiceTests has a method with the same body for each.
- **Why it is unnecessary:** A change to the service rights needs the same edit in two fixtures.
- **Recommendation:** Move the 0xF01FF mask assertion and the 0x2 and NO_ACCESS_CONTROL rows into NativeServiceTests. Then delete the two SetupTransactionTests methods.
- **Benefit:** Removes about 24 lines after the moves.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The unique assertions and rows move first.
- **Validation:** Compared line by line. Counter-argument: these are security rules, so extra tests are welcome. No check is lost, because every distinct row and mask is kept. The other two rows are covered by the 0x15 row and the untrusted-owner row in NativeServiceTests.

#### A4-NUT-4 · P3 · Delegate fields only rename internal methods

- **Location:** `tests/WinMon.NetworkSetup.Tests/NativeQueryCharacterizationTests.cs:24`; `tests/WinMon.NetworkSetup.Tests/NativeSecurityInvalidHandleCharacterizationTests.cs:12`; `tests/WinMon.NetworkSetup.Tests/NativeServiceGuardCharacterizationTests.cs:10`; `tests/WinMon.NetworkSetup.Tests/NativeStateReadAuthorizationCharacterizationTests.cs:13`; `tests/WinMon.NetworkSetup.Tests/StoppedServiceCharacterizationTests.cs:9`; `tests/WinMon.NetworkSetup.Tests/SetupCleanupGuardCharacterizationTests.cs:87`
- **Description:** Six fixtures declare 20 static Func and Action fields. Each field only points at an internal NativeService or SetupService method.
- **Why it is unnecessary:** The tests can call these methods directly. The fields add a second name and repeat each signature.
- **Recommendation:** Call the methods directly and delete the 20 fields.
- **Benefit:** Removes about 45 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only test call sites change.
- **Validation:** Every field is assigned a method group and never replaced, and the test project already compiles against these methods. Counter-argument: the short names make the tests easier to scan. NativeServiceTests calls the same methods directly and reads as well.

#### A4-NUT-5 · P3 · Temporary folder guards and junction code are copied between fixtures

- **Location:** `tests/WinMon.NetworkSetup.Tests/ArchiveExtractionCharacterizationTests.cs:456`; `tests/WinMon.NetworkSetup.Tests/InstalledTreeAndInventoryCharacterizationTests.cs:247`, `:212`; `tests/WinMon.NetworkSetup.Tests/InstallPreparationCharacterizationTests.cs:183`; `tests/WinMon.NetworkSetup.Tests/ProtectedInstallationCharacterizationTests.cs:144`, `:79`; `tests/WinMon.NetworkSetup.Tests/SetupCleanupGuardCharacterizationTests.cs:133`; `tests/MonCore.Windows.Tests/ProtectedServicePolicyInstallationTests.cs:232`
- **Description:** Six fixtures check the parent and the prefix of their folder before deleting it. Two fixtures also hold the same code that creates a junction with mklink.
- **Why it is unnecessary:** The folder comes from Directory.CreateTempSubdirectory with that same prefix, in a field that never changes. The check cannot fail.
- **Recommendation:** Delete the six checks and keep Root.Delete(true). Make CreateJunction internal and call it from ProtectedInstallationCharacterizationTests.
- **Benefit:** Removes about 48 lines: 30 for the checks and 18 for the junction code.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Cleanup still deletes only the folder that the fixture created.
- **Validation:** Each folder field is read-only or get-only and is set once by CreateTempSubdirectory. Counter-argument: a guard before a recursive delete is cheap insurance. It compares a value with the call that produced it, and newer fixtures such as CollectionTrafficRecorderTests delete the folder without it. The guard in ToolInstallationDetectionTestsBase was left out because that path is built by hand.

**Considered and rejected**

- Share the RecordingLease helpers: Each copy is a few lines and records into a different local list.
- Reflection on the NetworkSetupPackage constructor: The third audit recorded this as the remaining part of NUT-3. The reason still holds: production must not offer a way around publisher verification.
- Reflection in NativeReadOnlyTests: Four private LogDirectories methods are reached by reflection in an explicit elevated check. Making them internal would widen the production code to save a few test lines.
- Merge the handshake cases of SetupHostTests and SetupExchangeTests: The host tests run elevated file and service transactions from start to end. The exchange tests check messages only.

### WinMon.NetworkProbe.Tests

Tests the network probe tool and its socket workload. A few NUnit fixtures that run the tool entry point in process.

**Target:** net10.0-windows  
**Dependencies:** WinMon.NetworkProbe, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-NPT-1 · P3 · One scenario test is redundant and one file test is untagged

- **Location:** `tests/WinMon.NetworkProbe.Tests/SocketWorkloadTests.cs:79`, `:121`
- **Description:** UnknownScenario_IsRejected feeds an unknown command to the workload. The worker entry test does this through Program.Main. ReportUnderAFileIsRejectedBeforeStartingTheCapture creates a temp file without the Integration category.
- **Why it is unnecessary:** The first test repeats a stricter one. The second differs from its neighbour ExistingReport_IsNeverOverwritten, which has the tag.
- **Recommendation:** Delete UnknownScenario_IsRejected. Add [Category("Integration")] to the other test.
- **Benefit:** Removes 21 lines and one console-redirecting test, and adds one line.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The remaining test checks the exception type, message, output and exit code.
- **Validation:** WorkerEntryConvertsInvalidProtocolCommandsToTheExistingErrorAndExitCode("unknown") sends the same text and expects "ArgumentException: Unknown workload scenario.". Counter-argument: the deleted test calls SocketWorkload.RunAsync directly. The entry point calls the same method, and the exception type appears in the asserted text.

### WinMon.SensorService.Tests

Tests the sensor service and its collector manager. NUnit fixtures with fake sensor collectors.

**Target:** net10.0-windows; Store build net10.0-windows10.0.17763.0  
**Dependencies:** WinMon.SensorService, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

No supported finding.

**Considered and rejected**

- Task.Delay in SensorCollectorManagerTests: The two remaining delays prove that no replacement collector starts. A signal cannot prove that something did not happen.
- Share the three blocking sensor providers: Each one models a different native stall.

### WinMon.SensorSetup.Tests

Tests sensor setup paths and the PawnIO prerequisite. One own fixture plus linked shared setup tests.

**Target:** net10.0-windows  
**Dependencies:** WinMon.SensorSetup, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

No supported finding.

### WinMon.CollectionSetup.Tests

Tests collection setup, its data access rules and history clearing. Own fixtures plus linked shared setup tests.

**Target:** net10.0-windows  
**Dependencies:** WinMon.CollectionSetup, NUnit 4.6.1, NUnit3TestAdapter, Microsoft.NET.Test.Sdk

#### A4-CUT-1 · P3 · File and ACL tests run in the Unit scope

- **Location:** `tests/WinMon.CollectionSetup.Tests/CollectionDataClearTests.cs:11`, `:44`, `:60`, `:76`; `tests/WinMon.CollectionSetup.Tests/CollectionInstallTransactionTests.cs:49`, `:66`; `tests/WinMon.CollectionSetup.Tests/CollectionDataSecurityTests.cs:92`, `:131`
- **Description:** Eight tests create folders, files, locks or access rules on disk without the Integration category.
- **Why it is unnecessary:** docs/DEVELOPMENT.md puts file persistence and transactions in Integration. Only CollectionEnableTests has the tag among the project's own files.
- **Recommendation:** Add [Category("Integration")] to the eight tests.
- **Benefit:** Eight added lines. The Unit and Integration scopes then select what the docs say.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The full run still includes all eight tests.
- **Validation:** The same script found these tests, and their bodies were read. The other tests in these files use only fakes or in-memory descriptors, so a class-level tag would be too broad. Third audit item CUT-1 did not cover this.

**Considered and rejected**

- Share the host fixtures of the collection setup tests: SetupBeginTests records calls around an absent folder. CollectionInstallTransactionTests stages a real folder. CollectionEnableTests keeps service state in an elevated tree. Each supplies different host callbacks.

### Installers and tooling

Builds, signs, packages and tests the releases. Three Inno Setup scripts with shared includes, an MSIX manifest, PowerShell scripts in tools and three GitHub workflows.

**Target:** Inno Setup 6.7.3, MSIX, PowerShell 7  
**Dependencies:** Azure Artifact Signing, GitHub CLI, WinGet client, PawnIO 2.2.0

#### A4-IN-1 · P2 · Installer text is copied by hand through variables, compiler defines, guards and a fixture

- **Location:** `tools/New-Release.ps1:31`, `:63`; `packaging/WinMon.Mcp.iss:20`; `packaging/WinMon.iss:117`, `:130`; `tools/Test-InstallerServices.ps1:24`; `tools/Test-ReleaseSigning.ps1:47`; `tools/Generate-StringResources.ps1:28`
- **Description:** New-Release.ps1 looks up 27 strings with the same expression and checks them in five conditions. It then passes them to Inno Setup as 29 /D arguments. The three .iss files guard each one with a three-line #ifndef/#error block. Test-InstallerServices.ps1 repeats eight lookups, and Test-ReleaseSigning.ps1 keeps its own copy of all 27 strings.
- **Why it is unnecessary:** The repository already has a simpler path. Generate-StringResources.ps1 writes the ten uninstall messages from Strings.resx into a [CustomMessages] block. Adding one MCP message now means editing four places. The copies have drifted: the fixture says "An older WinMon version cannot replace a newer installation.", but Strings.resx says "A newer version is installed. Use the same or a newer installer." The network failure message is hard-coded in WinMon.iss and is missing from Strings.resx, against the rule in AGENTS.md. Defines pasted into Pascal quotes also need manual escaping, which New-Release.ps1 does for only one string.
- **Recommendation:** Extend Generate-StringResources.ps1 to write a [CustomMessages] block in each installer for the strings it uses. Read them with {cm:Name} in [Tasks] and CustomMessage('Name') in code. Delete the lookups, text defines, text guards and fixture strings. Move the hard-coded network failure message into Strings.resx.
- **Benefit:** Removes about 155 lines: 33 in New-Release.ps1, 87 guard lines (29 guards of 3 lines), 27 fixture entries and about 8 in Test-InstallerServices.ps1. About 35 generated lines replace them.
- **Effort:** M (1–4 hours)
- **Regression risk:** Medium. It touches every installer. A wrong message name fails when the message is used at run time.
- **Validation:** Counted the lookups, guards and arguments in the current files. Checked that the generated uninstall messages are already read through CustomMessage in setup and uninstall code. Strongest argument against: the guards stop a build with missing text. The generator can fail on a missing key in the same way, and the text is then in the script itself. Not compiled.

#### A4-IN-2 · P2 · Two service packaging scripts are copies, and collection evidence carries network names

- **Location:** `tools/New-SensorServicePackage.ps1:21`, `:62`; `tools/New-NetworkServicePackage.ps1:21`, `:35`, `:60`; `tools/New-Release.ps1:106`; `.github/workflows/network-service-validation.yml:53`
- **Description:** New-SensorServicePackage.ps1 repeats New-NetworkServicePackage.ps1 step by step: version check, key check, publish, sign, zip, manifest and signature. Only the names and the PawnIO input differ. The network script already takes a -Collection switch that changes the names.
- **Why it is unnecessary:** The security-sensitive key check and manifest signing have two copies to keep equal. The -Collection path was added by substitution and is incomplete. A collection bundle still writes network-service-signature.json and network-setup-signature.json, and its errors say "Network service publish failed." The manual validation workflow builds network and sensor bundles but no collection bundle.
- **Recommendation:** Keep one New-ServicePackage.ps1 with -Service Network, Sensor or Collection. Derive all names from it and keep the PawnIO step for Sensor. Update New-Release.ps1, the validation workflow, Test-ReleaseSigning.ps1 and RELEASING.md. Keep every key, hash and signature check.
- **Benefit:** Removes about 55 of 153 lines. One key check and one signing block remain for the three services, and evidence files get correct names.
- **Effort:** M (1–4 hours)
- **Regression risk:** Medium. The script produces signed release payloads. Test-ReleaseSigning.ps1 covers all three bundles with fake signing.
- **Validation:** Compared both scripts line by line and searched for the signature file names. Only the validation workflow and the scripts use them. Strongest argument against: separate scripts keep PawnIO out of the other services. One guarded step does the same.

#### A4-IN-3 · P3 · Three installer service flags always have the same value

- **Location:** `packaging/WinMon.iss:43`, `:18`, `:442`; `tools/New-Release.ps1:135`; `tools/Test-ReleaseSigning.ps1:80`; `tools/Test-InstallerServices.ps1:35`
- **Description:** WinMon.iss has separate compiler flags for the network, sensor and collection services. The three-way condition appears eight times. New-Release.ps1 sets all three from -CodeSign.
- **Why it is unnecessary:** No release can have a mixed set, and Test-ReleaseSigning.ps1 fails if the flags differ. Test-InstallerServices.ps1 still compiles all eight combinations. Six of them can never ship.
- **Recommendation:** Use one ServiceSetup flag. Merge the adjacent #if blocks. Compile only the signed and unsigned variants. Give Test-ServiceUninstall.ps1 the PawnIO fixture defines that the full variant needs.
- **Benefit:** Removes about 35 preprocessor lines from WinMon.iss and six of eight compiler runs from Test-InstallerServices.ps1.
- **Effort:** M (1–4 hours)
- **Regression risk:** Low. The shipped variants stay the same, and two scripts compile and exercise them.
- **Validation:** Searched every use of the three names in packaging, tools, tests, src and docs. Test-ServiceUninstall.ps1 is the only caller with a mixed set, as a test shortcut. Strongest argument against: the collection design proposed its own flag for bundles that might be missing. Signed packaging now always builds all three bundles or stops.

#### A4-IN-4 · P3 · The installer lifecycle scripts repeat their process helper and rejection checks

- **Location:** `tools/Test-McpInstaller.ps1:12`; `tools/Test-CliInstaller.ps1:14`; `tools/Test-InstallerMigration.ps1:37`; `tools/Test-Installer.ps1:33`, `:36`
- **Description:** Four scripts define a helper that runs an installer with a two-minute limit. The CLI and MCP copies are identical. Those two scripts also repeat the conflict, downgrade and cleanup checks with different file names.
- **Why it is unnecessary:** The copies behave differently. Test-Installer.ps1 kills a stalled installer. The other three only throw, so the stalled installer keeps running while the cleanup starts the uninstaller.
- **Recommendation:** Move one helper that kills on timeout into a small dot-sourced file, as TestResults.ps1 already does for Verify.ps1. Move the shared conflict and downgrade checks there with the executable name as a parameter.
- **Benefit:** Removes about 35 lines and gives all four scripts the same timeout behaviour.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Only disposable-runner tests change.
- **Validation:** A diff of the CLI and MCP helpers shows no difference. Read all four copies. Strongest argument against: standalone scripts are easy to copy to a test machine. All of them already need other files from the repository or its artifacts folder.

#### A4-IN-5 · P3 · The verification self-check retests the same lookup for ten skip entries

- **Location:** `tools/Test-Verification.ps1:72`, `:36`, `:103`; `tools/TestResults.ps1:123`
- **Description:** TestResults.ps1 decides whether a skip is allowed with one table lookup and one reason comparison. Test-Verification.ps1 proves that at lines 30 to 37. It then repeats the accept and reject pair for individual table entries, copying each test name and reason.
- **Why it is unnecessary:** The repeated cases check table data, not another code path. A changed skip reason must be edited in the test, in the table and in the self-check. A wrong table entry already fails the real run as an unexpected skip.
- **Recommendation:** Keep one case for each rule: plain reason, OneTimeSetUp prefix, list of reasons, linked Sensor Setup entry and Store variant. Delete the other per-entry cases.
- **Benefit:** Removes about 55 of 165 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The rules stay covered, and real runs still reject unknown skips.
- **Validation:** Traced each case through Get-TestSummary. The cases at lines 64-69, 73-76 and 84-131 use the same branch. The self-check runs at the start of every Verify.ps1 run. Strongest argument against: DEVELOPMENT.md says the self-check rejects changed reasons. One case for each rule still proves that.

#### A4-IN-6 · P3 · The MCP installer repeats its helper launch and cleanup message

- **Location:** `packaging/WinMon.Mcp.iss:252`, `:201`, `:241`, `:271`
- **Description:** RegisterClient and UnregisterClient each choose between two ExecAndLogOutput calls that differ only in the callback. UnregisterClient also builds the same "left unchanged" message twice.
- **Why it is unnecessary:** The recent Claude diagnostics change had to add the same branch to both procedures.
- **Recommendation:** Add one RunHelper function that picks the callback, and one ReportCleanupSkipped procedure. Keep the elevated original-user branch in RegisterClient.
- **Benefit:** Removes about 12 lines. The next change to client output handling has one place.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The calls and messages stay the same. Test-McpInstaller.ps1 does not register clients, so check that part by hand.
- **Validation:** Compared both procedures in the current file and in the diff since 22eef9b3. Strongest argument against: the callback must stay off for Codex, or its output would appear in the Claude message. The shared function keeps that branch.

#### A4-IN-7 · P3 · The CLI installer has a second PATH parser

- **Location:** `packaging/WinMon.Cli.iss:72`; `packaging/InstallGuards.iss:25`
- **Description:** PathContains splits PATH and compares entries with the same rules as RemovePathEntry in the shared include.
- **Why it is unnecessary:** An entry is present exactly when RemovePathEntry changes the value. The two parsers must otherwise stay equal by hand.
- **Recommendation:** Delete PathContains. Compare RemovePathEntry(Current, Directory) with Current in RemovePath and AddCliPath.
- **Benefit:** Removes 11 lines and one parser.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. Both callers come after the include. Test-CliInstaller.ps1 checks adding and removing the entry.
- **Validation:** Traced empty values, empty entries and a trailing semicolon. RemovePathEntry returns the input unchanged when nothing matches. Strongest argument against: PathContains states the intent more clearly. A one-line wrapper can keep the name if wanted.

#### A4-IN-8 · P3 · Test-McpPackage has a path for a plugin ZIP that is no longer built

- **Location:** `tools/Test-McpPackage.ps1:18`, `:44`, `:17`; `tools/Test-ReleaseSigning.ps1:262`
- **Description:** The script accepts -PluginArchive and expands it. It also accepts -TestProject for a different SDK test project.
- **Why it is unnecessary:** Releases stopped producing the standalone plugin ZIP, and a release test forbids it. No script, workflow or document passes either parameter.
- **Recommendation:** Remove both parameters and the archive branch. Always stage the plugin from the source folder and use the fixed test project.
- **Benefit:** Removes two parameters and about 9 lines.
- **Effort:** S (under 1 hour)
- **Regression risk:** Low. The documented command does not use either parameter.
- **Validation:** Searched the whole repository for both names. Strongest argument against: the branch can also expand the MCP portable ZIP, because it looks for claude-code-plugin inside. No documented step does that, and Test-ReleaseSigning.ps1 already checks the plugin in that ZIP.

**Considered and rejected**

- Share ConflictsWithRegisteredProduct between the installers: Each installer checks different products. The common directory test is already shared.
- Remove -DisableNuGetAudit, -SkipTests, -PreviewOptions and -SkipSdkIntegration: Each one is documented for a specific use.
- Delete scripts that no workflow runs: Every script in tools is referenced by a document, workflow or another script.

## Cross-project findings

These patterns connect the findings above. They are not counted again.

### One rule, several copies

- **App name or process name.** The rule that shows an app name and falls back to the process name is repeated in Ask AI (A4-WA-13), in Controls (A4-WA-23) and in four WinMon.Cli files: `ActivityReport.cs:83`, `ProcessesTab.cs:36`, `TrafficCommand.cs:172` and `UsageTab.cs:35`. One member on `ProcessUsage` in MonCore could serve the copies that follow the same rule. Some Controls copies also use the product name, so they need a separate check.
- **Network quality.** Four WinMon copies (A4-WA-4) and `src/WinMon.Cli/ConnectionsTab.cs:156` turn the same flags into a message. They do not agree on order.
- **Saved incident files.** WinMon.Mcp lists `.wmincident` files twice (A4-MCP-10). `src/WinMon/Controls/FlightRecorderWindow.SavedIncidents.cs:39` holds a third copy.
- **Adding bytes without overflow.** Three copies are in MonCore (A4-MC-3) and a fourth is in `src/MonCore.Windows/Monitoring/BackgroundAppTraffic.cs:118`.
- **Native declarations.** DXGI (A4-MW-1), Authenticode (A4-MW-2) and pipe security (A4-MW-7) are each declared more than once inside MonCore.Windows. The setup helpers link six files from this project, so keep any shared file free of new dependencies.

### Production members that only tests use

This appears in A4-MW-10, A4-WA-9, A4-WA-31, A4-CLI-2 and A4-NS-1. Each one keeps a second path that real use never takes. Point the tests at the real path and delete the extra one.

### Older tests beside newer characterization tests

Many fixtures gained a later, more exact fixture, and the older tests stayed (A4-MWT-1, A4-MCT-2, A4-NST-1, A4-NUT-2, A4-MWT-4, A4-MCT-4, A4-NST-2, A4-MCT-6, A4-WT-11, A4-CT-2, A4-MT-3, A4-SH-1). Each finding names the test that covers the removed one. Check that pairing again before you delete.

### Tests that expect a NullReferenceException

These tests pass null where the type forbids it and then expect the crash (A4-MCT-1, A4-MWT-3, A4-WT-7, A4-WT-12, A4-MT-4). They fix an accident in place and block safer code. Tests that check recovery after a fault are different and should stay.

### File tests in the Unit scope

Some file, registry and access-control tests lack the Integration category (A4-MCT-3, A4-CUT-1, A4-NUT-1, A4-NPT-1). The Unit scope is meant to exclude them.

### Small methods and forced inlining

Splitting code to lower complexity scores left one-caller helpers and `AggressiveInlining` on methods that run once per request or key press (A4-MCP-9, A4-CLI-3, A4-CLI-5). Some similar methods in MonCore are on sampling paths. Measure those before changing them.

### Repeat of earlier findings

Several items from the third audit were fixed where they were reported but remain nearby. Examples are A4-WA-18, A4-MCP-1, A4-WT-3, A4-WT-9 and A4-NP-2. When you fix a repeated pattern, search the whole repository for it once.

## Recommended remediation roadmap

Every finding has one place here. Make one commit per logical change, and run the full `Verify.ps1` before calling a change done. Findings that touch views also need the matching smoke modes, and hot-path changes need a measurement before and after.

### 1. Quick wins

Small, local changes with low risk.

- **Unused code and settings:** A4-MC-4, A4-MW-10, A4-WA-10, A4-WA-11, A4-WA-31, A4-WA-39, A4-IN-8, A4-NS-1, A4-NS-2, A4-WT-1, A4-WT-5, A4-WT-10, A4-MT-1
- **Tests already covered, or tests of accidents:** A4-MCT-1, A4-MWT-1, A4-MCT-2, A4-NPT-1, A4-NST-1, A4-MWT-3, A4-NUT-2, A4-MWT-4, A4-MWT-5, A4-MWT-6, A4-MCT-4, A4-NST-2, A4-MCT-6, A4-EH-1, A4-WT-6, A4-WT-7, A4-WT-11, A4-WT-12, A4-CT-2, A4-MT-3, A4-MT-4, A4-SH-1
- **Test categories:** A4-MCT-3, A4-CUT-1, A4-NUT-1
- **Local simplification in the libraries:** A4-MC-1, A4-MC-2, A4-MC-3, A4-MW-8, A4-MW-9
- **Local simplification in the app:** A4-WA-7, A4-WA-8, A4-WA-12, A4-WA-13, A4-WA-14, A4-WA-15, A4-WA-16, A4-WA-17, A4-WA-20, A4-WA-21, A4-WA-22, A4-WA-23, A4-WA-24, A4-WA-25, A4-WA-27, A4-WA-28, A4-WA-29, A4-WA-30, A4-WA-34, A4-WA-35
- **Tests that keep an accident in the app's behaviour:** A4-WT-13, A4-SH-2. Fix the source line and the test together.
- **Local simplification in the CLI and MCP server:** A4-MCP-3, A4-MCP-4, A4-MCP-6, A4-MCP-7, A4-MCP-8, A4-MCP-9, A4-MCP-10, A4-CLI-1, A4-CLI-3, A4-CLI-4
- **Tooling and documents:** A4-IN-5, A4-IN-6, A4-IN-7, A4-NP-2

### 2. High-value simplifications

Start with the four that also remove differences in behaviour: A4-WA-5, A4-WA-4, A4-WA-1 and A4-MW-2.

- **App:** A4-WA-2, A4-WA-3, A4-WA-18, A4-WA-19, A4-WA-26, A4-WA-37, A4-WA-38
- **Libraries and services:** A4-MW-1, A4-MW-3, A4-MW-5, A4-MW-6, A4-SS-1, A4-CS-1
- **CLI and MCP server:** A4-MCP-1, A4-MCP-2, A4-MCP-5, A4-CLI-5
- **Installers and tooling:** A4-IN-2, A4-IN-4
- **Tests, smoke checks and benchmark:** A4-WA-6, A4-WA-32, A4-WA-33, A4-PF-1, A4-MWT-2, A4-NUT-3, A4-NUT-4, A4-NUT-5, A4-MCT-5, A4-NST-3, A4-WT-2, A4-WT-8, A4-WT-9, A4-WT-4, A4-WT-14, A4-WT-15, A4-CT-1, A4-MT-2

### 3. Larger architectural improvements

These cross a boundary, need a decision or need a wider check.

- **Network probe:** decide on A4-NP-1 first. If the capture half goes, A4-NP-2 and A4-NPT-1 are no longer needed.
- **Installer text and flags:** do A4-IN-1 and A4-IN-3 together, then test the installers.
- **Setup helpers:** A4-MW-7, A4-NU-1 and A4-NU-2 affect elevated code. Review them as security changes and test install, repair and removal.
- **Shared types and settings:** A4-MW-4, A4-WA-9, A4-WA-36, A4-CLI-2, A4-CLI-6
- **Test access to private members:** A4-WT-3

## Audit coverage

All 32 projects and both extra groups were audited. The solution, `WinMon.sln`, holds 29 of the 31 project files. The three projects outside it were found by searching the whole repository.

| Target | Kind | In solution | Status | What was read |
|---|---|---|---|---|
| MonCore | Project | Yes | Audited | All 61 source files were read, including the bodies of ServiceTree, the four archives and every file changed since 22eef9b3. Nothing was built or run. |
| MonCore.Ai | Project | Yes | Audited | Every file was read. src/WinMon/Ai was searched for overlapping protocol, streaming, history and budget code; AiClient, AiSavedMessage, AiCredentials and AiText were read whole, AiDataTool in part, the other files by search only. |
| MonCore.Windows | Project | Yes | Audited | Essentially all source files outside obj and bin were read, including the hardware inventory, stress, history-event, dump, GPU, startup, background traffic, reliability and hang-detection code. A few closing or header lines of NetworkServiceClient, WindowsConnections and some other files were not. Nothing was built and no tests were run. One read-only native memory query was run to check a finding. |
| MonCore.Headless | Project | Yes | Audited | Every file was read. It has no changes since 22eef9b3. |
| MonCore.Terminal | Project | Yes | Audited | Every file was read. It has no changes since 22eef9b3. |
| MonCore.Mcp | Project | Yes | Audited | Every file was read, including the changed McpObservationModels. |
| WinMon | Project | Yes | Audited | Three auditors split this project. Read in full: MainWindow, App, Ai, Monitoring, Updates and Shortcuts code, almost all of Controls, and the C# files in Diagnostics, Preferences, Stress, DiskSpeed, SpeedTest, MemorySpeedTest and PerformanceTests. All 2,195 string keys were checked by script. Read in part: GuideWindow.xaml, App.xaml, the ends of AboutWindow, ThirdPartyLicenses and three benchmark smoke files, the ThemeFinishes colour tables, ChartPaletteFile, NamedChartPalette and short stretches of the diagnostics. MainWindow.xaml was only searched. Not read: AiSettingsSection.xaml, the CustomPalette XAML, PerformanceTestsWindow.xaml and the benchmark page XAML. |
| WinMon.Cli | Project | Yes | Audited | All .cs files and the project file were read fully. Tests were searched, not read. Linked WinMon files were not audited here. |
| WinMon.Mcp | Project | Yes | Audited | All .cs files, the project file and the Claude Code plugin files were read fully. MonCore.Mcp was read in part for context. Tests and the installer script were searched, not read. |
| WinMon.NetworkService | Project | Yes | Audited | All source files read. No source changed since 22eef9b3. |
| WinMon.NetworkSetup | Project | Yes | Audited | All source files read. No source changed since 22eef9b3. |
| WinMon.SensorService | Project | Yes | Audited | All source files read. Licence texts and lock files were not reviewed. No source changed since 22eef9b3. |
| WinMon.SensorSetup | Project | Yes | Audited | All source files read. No finding of its own. |
| WinMon.CollectionService | Project | Yes | Audited | All source files read. No source changed since 22eef9b3. |
| WinMon.CollectionSetup | Project | Yes | Audited | Project file, SetupHelper.props and all COLLECTION_SETUP branches read. No finding of its own. |
| CpuTemperatureProbe | Project | No | Audited | Source, project file and README read. No finding. |
| TemperatureProbe | File-based app | No | Audited | Source read. No finding. |
| WinMon.NetworkProbe | Project | Yes | Audited | All source files and README read. No source changed since 22eef9b3. |
| WinMon.Performance | Project | No | Audited | All source files read. The benchmark was not run. |
| WinMon.AppExitHost | Project | Yes | Audited | All source files read fully. |
| MonCore.Tests | Project | Yes | Audited | All fixtures read fully. |
| MonCore.Windows.Tests | Project | Yes | Audited | Read fully: all fixtures except those named next. Read in part, with only a short tail left: ServiceControlCharacterizationTests and GpuThermalLifetimeTests. No fixture was left unread. |
| MonCore.Headless.Tests | Project | Yes | Audited | All six files read fully. |
| WinMon.Tests | Project | Yes | Audited | Of 305 files, 137 were read in full (about 43,600 lines), including every file over 310 lines. Another 54 were read in part (about 8,100 lines). The other 114 (about 18,300 lines) were only searched. All 305 went through a scan for copied blocks. The limitations section names the 114 files. |
| tests/Shared (linked sources) | Linked sources | n/a | Audited | All source files read fully. |
| WinMon.Cli.Tests | Project | Yes | Audited | All source files read fully. |
| WinMon.Mcp.Tests | Project | Yes | Audited | All source files read fully. |
| WinMon.NetworkService.Tests | Project | Yes | Audited | All fixtures read fully. |
| WinMon.NetworkSetup.Tests | Project | Yes | Audited | Read fully: all fixtures, including the package, wire and handshake tests and the linked NetworkSetupPackageTests. Read in part: a middle section of SetupTransactionTests. |
| WinMon.NetworkProbe.Tests | Project | Yes | Audited | Read fully. |
| WinMon.SensorService.Tests | Project | Yes | Audited | All seven files read fully. |
| WinMon.SensorSetup.Tests | Project | Yes | Audited | Own fixture read fully. Linked files are counted under WinMon.NetworkSetup.Tests. |
| WinMon.CollectionSetup.Tests | Project | Yes | Audited | All own fixtures read fully. Linked files are counted under WinMon.NetworkSetup.Tests. |
| Installers and tooling | Packaging and scripts | n/a | Audited | All listed files read. Focus on WinMon.Mcp.iss and the release scripts changed since 22eef9b3. No installer was compiled and no script was run. tools/WinMon.Performance is outside this assignment. |

### Exclusions

- Build output (`bin`, `obj` and the Git-ignored `artifacts` folder), generated string code, lock files, licence texts and images.
- MacMon and LnxMon, which use the MonCore packages but live in other repositories.
- 112 ideas were considered and rejected. They are listed under their projects so they need not be raised again. Most were rejected because security, reliability, compatibility or testing justifies the code.

### Limitations

- "Audited" means that an auditor examined the project against every criterion. It does not mean that every line was read. The table states what was read in part or only searched. WinMon.Tests is the largest gap: near copies or repeated cases may remain in the 114 files listed below.
- Nothing was compiled or run, so treat each recommendation as unproven until the change builds and its tests pass.
- Two test files changed in `00a0ad11` after the audited commit: `TerminalColorTests.cs` and `BackgroundTrafficViewTests.cs`. A4-CT-1 cites the first one, and the cited line still matches there.

<details>
<summary>WinMon.Tests files that were only searched (names without the <code>Tests.cs</code> ending)</summary>

ActionDrawer, ActivityPanelButton, AiText, AppInfo, AppStartupCharacterization, AppearancePreviewCharacterization, BackgroundCollectionOperation, BackgroundCollectionReadiness, BackgroundCollectionStatus, BackgroundRecentCatchup, BackgroundTrendReader, BenchmarkChartCharacterization, CaptureInfo, ChartPaletteFile, ChartPreferences, ChartRangeSelectionCharacterization, ChartSnapshot, ChartTypeSelectionCharacterization, CloudflareSpeedTestClient, CollectionInstaller, CollectionSetupRequest, ConnectionStateCharacterization, ConnectionsKeyboardCharacterization, CpuAlternativeSelectionCharacterization, CpuControlNavigationCharacterization, CpuGraphKeyboardCharacterization, CpuLogicalSelectionCharacterization, CpuMarkerHitCharacterization, CpuMouseMoveCharacterization, CsvDialogCharacterization, CsvExportOperations, DiskBenchmark, DiskTraceLedger, FlightRecorderParity, FocusDetails, GaugeReadoutText, GaugeStripCharacterization, GlobalHotkey, GraphTimeline, GuideNavigationCharacterization, GuideTargetCharacterization, GuidedTourExitCharacterization, HardwareInfoText, HardwareInventory, HistoryCoverageCharacterization, InfoRefreshCharacterization, MetricDetails, MetricReadout, MonitoringLayer, NetworkScale, NetworkSpeedTest, PaletteDescriptionCharacterization, PerformanceRecorder, PinPersistence, PreferenceValidationCharacterization, ProcessActionUpdateCharacterization, ProcessAppNameProvider, ProcessControlClose, ProcessControlUi, ProcessController, ProcessCount, ProcessGraphData, ProcessGrouping, ProcessIconProvider, ProcessImagePathProvider, ProcessKind, ProcessPins, ProcessPriorityChanger, ProcessRetention, ProcessRowFocus, ProcessRowKeyboardCharacterization, ProcessTerminator, RecorderEventFailureCharacterization, ResourceTrendGraph, ResourceTrendKeyboardCharacterization, ResourceTrendLifecycle, ResourceTrendView, SamplingSeriesCharacterization, SavedIncidentErrorCoverage, ServiceActionOperations, ServicePinRoutingCharacterization, ServiceProcessSelectionCharacterization, ServiceRanking, ServiceRefreshCharacterization, ServiceSetupBatch, ServiceUninstallController, SnapshotPlacement, StartMenuShortcut, StartupAppsRefreshCharacterization, StartupInventoryCoverage, StartupLoadMatcher, StartupRegistration, StoreBuild, StressChartCharacterization, StressWorkerProtocol, StringResource, TableMetricText, ThemeChipContrast, ToolWindowStateCharacterization, TourNarration, UpdateLauncherCharacterization, UpdateNotice, UpdateRestartArgumentGuard, UsageMenuCharacterization, UsageSortingCharacterization, UsageView, WindowDumpGuardCharacterization, WindowNetworkInitializationCharacterization, WindowPosition, WindowRestartHandoffCharacterization, WindowServiceExecutionCharacterization, WindowStateCharacterization, WindowsIncidentDiskTrace, ZZZZChartAccessibilityCharacterization

</details>
