# WinMon Ponytail remediation

## December 22 quick wins

These are the 79 quick wins from the [fourth audit](ponytail-audit.md): 75 are fixed, 3 are partly fixed and 1 is unchanged. The first 77 commits run from `1551da0a` to `24d64a00`, on top of `cd420ec6`. The two installer commits came later and have not been compiled. The other findings in that audit are untouched.

Only focused checks ran on the combined tree: the desktop, Store and benchmark builds (0 warnings), 1,636 tests in six projects, and the `capture` and `feature` smoke modes. The full `Verify.ps1` run and the other smoke modes did not run.

The UI benchmark is unresolved. Two alternating runs of each build gave identical pixels, and allocation was within about 1%. Times were mixed: the live view took 4.66 and 4.84 ms before and 4.37 and 3.50 ms after. The grouped view with pinned and selected rows took 5.68 and 6.08 ms before and 8.09 and 7.05 ms after. A longer rerun was stopped before it could show whether that slowdown is real.

### Finding checklist and commits

| ID | Priority | Status and commit | Finding and notes |
|---|---|---|---|
| A4-MC-4 | P3 | Fixed · `6532fc1e` | Leftover one-line forwarders and a counter that repeats a set's Count |
| A4-MW-10 | P3 | Fixed · `9e647e4f` | The setup package keeps network-only overloads that production never calls |
| A4-WA-10 | P3 | Fixed · `c570624e` | JSON attributes on AiMessage have no effect |
| A4-WA-11 | P3 | Fixed · `ad988f88` | A hidden ProcessRow is built for each window and never shown |
| A4-WA-31 | P3 | Fixed · `b1e544b9` | Connections keeps an old combined network column only for tests |
| A4-WA-39 | P3 | Fixed · `25d8103c` | Four string keys have no user in the app |
| A4-IN-8 | P3 | Partly fixed · `55c6e6fa` | Test-McpPackage has a path for a plugin ZIP that is no longer built. `-PluginArchive` stays because `docs/design/RELEASE-ASSET-REDUCTION.md` documents it. |
| A4-NS-1 | P3 | Fixed · `98219900` | Production classes carry overloads that only tests call |
| A4-NS-2 | P3 | Fixed · `e3c9bb0b` | NativeProcessOwners only forwards to a static class |
| A4-WT-1 | P2 | Fixed · `4651bef3` | Dead fixture code left behind when the harness failure tests were removed |
| A4-WT-5 | P3 | Fixed · `3fc60e8f` | Seventeen artifact-directory test parameters that nothing sets |
| A4-WT-10 | P3 | Fixed · `c85c303f` | Unused benchmark members on two prepared fixtures |
| A4-MT-1 | P2 | Fixed · `56e3b0e5` | Benchmark entry points that nothing calls |
| A4-MCT-1 | P2 | Fixed · `2bd46606` | Tests pin accidental NullReferenceExceptions for null-forgiven inputs |
| A4-MWT-1 | P2 | Fixed · `8cc61f10` | Older ValidateSnapshot tests repeat the snapshot characterization fixture |
| A4-MCT-2 | P3 | Fixed · `fd817035` | Nine older tests are subsets of characterization tests |
| A4-NPT-1 | P3 | Fixed · `e09e402e` | One scenario test is redundant and one file test is untagged |
| A4-NST-1 | P3 | Fixed · `3c724421` | Clock calibration tests repeat the boundary fixture |
| A4-MWT-3 | P3 | Fixed · `4a999002` | Three checks pin accidental NullReferenceExceptions |
| A4-NUT-2 | P3 | Fixed · `1eb10a9f` | Four older archive extraction tests repeat the characterization fixture |
| A4-MWT-4 | P3 | Fixed · `6cb84391` | Older policy and history event tests repeat newer fixtures |
| A4-MWT-5 | P3 | Fixed · `8401a2ed` | A hardware test pins the order in which row values are read |
| A4-MWT-6 | P3 | Fixed · `e060a456` | Three small tests repeat another test or test only .NET |
| A4-MCT-4 | P3 | Fixed · `8a1ea956` | Eight more older tests are covered by later table tests |
| A4-NST-2 | P3 | Fixed · `e2ca6ea5` | Four older ledger and probe tests are covered by characterization tests |
| A4-MCT-6 | P3 | Fixed · `341a62d5` | Four more older traffic and CSV tests are covered by characterization tests |
| A4-EH-1 | P3 | Fixed · `05803b4e` | The diagnostic host starts a process for each mode to test one shared failure path |
| A4-WT-6 | P3 | Fixed · `1551da0a` | Keyboard tests repeat every case on four tabs although the shortcuts ignore the tab |
| A4-WT-7 | P3 | Partly fixed · `db9c4002` | Tests pin NullReferenceException for nulls that the types forbid. The test for the deliberate null check in `ProcessRow.Update` stays. |
| A4-WT-11 | P3 | Fixed · `52128e1d` | Three tests repeat cases that another fixture already checks |
| A4-WT-12 | P3 | Partly fixed · `055957a5`, `13dbb12e` | More tests pin failures for inputs that the app cannot produce. The tests for the deliberate null checks in `ObserveForCaptures` and `PreferenceStore.SaveAsync` stay. |
| A4-CT-2 | P3 | Fixed · `a9ac1523` | A saved-sort test repeats two WatchState cases |
| A4-MT-3 | P3 | Fixed · `411ae45c` | Archive and size-limit tests repeat the characterization cases |
| A4-MT-4 | P3 | Fixed · `440159e7` | Hardware projection tests pin exceptions for nulls that the types forbid |
| A4-SH-1 | P3 | Fixed · `44845ddc` | Tool update installs are tested twice, with two fake releases |
| A4-MCT-3 | P3 | Fixed · `1c8748f1` | Two newer file tests lack the Integration category |
| A4-CUT-1 | P3 | Fixed · `ebb6dbe6` | File and ACL tests run in the Unit scope |
| A4-NUT-1 | P3 | Fixed · `2f85101c` | Six file and registry tests run in the Unit scope |
| A4-MC-1 | P3 | Fixed · `0fdab3c2` | The bounded JSON array and list converters are copies, and their Write methods never run |
| A4-MC-2 | P3 | Fixed · `2235fbac` | Incident validation builds four throwaway frames per observation to check process lists |
| A4-MC-3 | P3 | Fixed · `214a5ddb` | Saturating addition of traffic bytes is written three times |
| A4-MW-8 | P3 | Fixed · `25ca017c` | Disk media matching counts by hand and returns a pair that the caller joins again |
| A4-MW-9 | P3 | Not changed | Both wire formats hand-write Stream.ReadExactlyAsync. Sharing the read would change an end-of-stream message that a test pins and another writes to the trace log. |
| A4-WA-7 | P3 | Fixed · `45660373` | The three temperature peak searches are one loop written three times |
| A4-WA-8 | P3 | Fixed · `10dd656b` | Eight copies of the Ask AI live-sample lookup, and three skip the failure check. After a failed sampling attempt, all Ask AI live readings now report no fresh readings. |
| A4-WA-12 | P3 | Fixed · `47ce9190` | AiHistorySkill repeats its metric list and its result ending |
| A4-WA-13 | P3 | Fixed · `3c0b7e4e` | Ask AI readers repeat the process match and process name rules |
| A4-WA-14 | P3 | Fixed · `3f7f62d8` | Two parsers read the same clock time from a history question |
| A4-WA-15 | P3 | Fixed · `499d9482` | The detailed history text checks for a gap 19 times in one method |
| A4-WA-16 | P3 | Fixed · `0ae4853c` | Selection and remainder updates still re-apply unchanged resource references |
| A4-WA-17 | P3 | Fixed · `01e9732e` | UsageText.Bytes creates a five-item array on every call |
| A4-WA-20 | P3 | Fixed · `f7f2cf1f` | Column heading ranking code is copied in three views |
| A4-WA-21 | P3 | Fixed · `3bf41ec3` | CpuGraph maps metrics to brush keys in four places |
| A4-WA-22 | P3 | Fixed · `76a14e76` | CpuGraph repeats its hover tooltip and processor lookup |
| A4-WA-23 | P3 | Fixed · `e7eb4cc0` | The process display name rule is copied in three Controls files |
| A4-WA-24 | P3 | Fixed · `bb2a567e` | ProcessesView calculates the remainder row in two places |
| A4-WA-25 | P3 | Fixed · `06f222e0` | A services capture report ranks the whole history once per service |
| A4-WA-27 | P3 | Fixed · `8b698779` | ResourceTrendGraph draws its lines with two copies of the same loop |
| A4-WA-28 | P3 | Fixed · `4978a4e5` | Longer-trend values are formatted by two copies of the same switch |
| A4-WA-29 | P3 | Fixed · `aa32ff59` | Ask AI repeats the same hide-when-empty style four times |
| A4-WA-30 | P3 | Fixed · `adbbe6fe` | Crash exception text is built twice in the Flight Recorder |
| A4-WA-34 | P3 | Fixed · `8c02c469` | Two flight recorder checks read private rows through reflection |
| A4-WA-35 | P3 | Fixed · `bad3de17` | The theme to palette lookup dispatches on string length by hand |
| A4-WT-13 | P3 | Fixed · `24d64a00` | A test keeps a sparkline that paints nothing. A small graph now draws a dot when its samples share one bin. |
| A4-SH-2 | P3 | Fixed · `badcfcac` | A test keeps signed hashes that end in a line feed. A signed hash that ends in a line feed is now rejected when the manifest is checked. |
| A4-MCP-3 | P3 | Fixed · `04c67119` | The archive failure filter is spelled out in six tools beside a method that already holds it |
| A4-MCP-4 | P3 | Fixed · `4220ee11` | The default data folder is built in five tools, and usage history has its own path check. `get_usage_history` now rejects a path with a second colon or a NUL, as the other archive tools do. |
| A4-MCP-6 | P3 | Fixed · `86308690` | Console cancellation uses a lock and a flag only to protect a disposed token source |
| A4-MCP-7 | P3 | Fixed · `a4a14eb3` | About 20 UTC conversions remain although the response writer now converts every timestamp |
| A4-MCP-8 | P3 | Fixed · `0aaabbad` | The optional process identity rule is written five times |
| A4-MCP-9 | P3 | Fixed · `6801e176` | Request checks are forced inline in tools that run once per request |
| A4-MCP-10 | P3 | Fixed · `f795e25f` | Incident files are listed by two copies of the same filter |
| A4-CLI-1 | P3 | Fixed · `70030bea` | The hardware report formats a section twice |
| A4-CLI-3 | P3 | Fixed · `6ed623e3` | The key handler sorts by digit in two places and uses range tricks meant for hot loops |
| A4-CLI-4 | P3 | Fixed · `8a26ba08` | Commands bypass the shared report helpers |
| A4-IN-5 | P3 | Fixed · `06fdc38c` | The verification self-check retests the same lookup for ten skip entries |
| A4-IN-6 | P3 | Fixed · `817bb3c9` | The MCP installer repeats its helper launch and cleanup message. Not compiled or tested: the Inno Setup compiler is not on this machine. |
| A4-IN-7 | P3 | Fixed · `6e8233fe` | The CLI installer has a second PATH parser. Not compiled or tested, as for A4-IN-6. |
| A4-NP-2 | P3 | Fixed · `ee6e055f` | The README and a row type still describe the removed ledger |

## December 21 third audit

All 107 findings from the third audit (`git show faba9662:docs/audits/ponytail-audit.md`) landed: 101 fully and 6 in part. Each finding has its own commit, between `faba9662` and `22eef9b3` on top of `9fa091da`, except where two findings changed the same lines; those commits name every ID they cover. The committed tree was built at each project-group boundary, and all builds had 0 warnings and 0 errors. Only focused tests ran.

| Priority | Findings | Fixed | Partly fixed |
|---|---:|---:|---:|
| P1 | 3 | 3 | 0 |
| P2 | 33 | 30 | 3 |
| P3 | 71 | 68 | 3 |
| Total | 107 | 101 | 6 |

### Finding checklist and commits

| Project | Priority | ID | Status and commit | Finding and what remains |
|---|---|---|---|---|
| MonCore | P1 | MC-1 | Fixed · `8a02ce23` | The static string pool for restored history grows for the life of the process |
| MonCore | P2 | MC-2 | Fixed · `9a3eeb1f` | Five copies of gzip and bounded JSON archive I/O with different error contracts |
| MonCore | P3 | MC-3 | Fixed · `f1b67059` | Windows-only CPU snapshot types live in the portable library |
| MonCore | P3 | MC-4 | Partly fixed · `c19036bf`, `0707e06e` | Sample-time arithmetic is copied across seven helpers `ConnectionTrafficTotals.Moment` keeps its truncated-millisecond origin (pinned by a characterization test), and `CpuGraph.Moment` stays as a forwarder for its 40 callers. |
| MonCore | P3 | MC-5 | Fixed · `45efc7d4`, `1b861940` | `ConnectionHistory.Captures` copies the whole history on every read |
| MonCore | P3 | MC-6 | Fixed · `5ae5b9e6` | Flow identity records are built three times per flow per network tick |
| MonCore.Windows | P2 | MW-1 | Fixed · `a7ce6d21` | `NetworkServiceIdentity` is an older and weaker copy of `ProtectedServiceIdentity` |
| MonCore.Windows | P2 | MW-2 | Fixed · `2da428c1` | SCM handle, status struct and imports are declared four times |
| MonCore.Windows | P3 | MW-3 | Fixed · `2da428c1` | PDH and process-handle imports are pasted into each file |
| MonCore.Windows | P3 | MW-4 | Fixed · `0d9ef614` | The terminator repeats the control target, and the priority target only forwards |
| MonCore.Windows | P3 | MW-5 | Fixed · `494e2333` | The throttled background read is implemented twice |
| MonCore.Windows | P3 | MW-6 | Fixed · `553bf9ac` | Unused protocol members and a duplicated wire limit |
| MonCore.Windows | P3 | MW-7 | Fixed · `9f62e411` | An enum switch that equals `ToString()` |
| MonCore.Headless | P2 | MH-1 | Fixed · `11e23999` | Provider contracts with no implementation, no typed consumer or an unused member |
| MonCore.Headless | P3 | MH-2 | Fixed · `1ebfbd00` | Shared assemblies report version 0.1.0-preview.4 |
| WinMon | P1 | WA-1 | Fixed · `f430c4d4`, `22eef9b3` | The Connections tab re-implements `ConnectionQuery` and can list different rows |
| WinMon | P2 | WA-2 | Fixed · `135096e3` | The elevated setup protocol is implemented twice, and the copies have drifted |
| WinMon | P2 | WA-3 | Fixed · `8c325c2a` | The update check and download are duplicated, and the tool copy ships unused in WinMon.exe |
| WinMon | P2 | WA-4 | Fixed · `c1d7e1e5` | 74 string resource keys are never used |
| WinMon | P2 | WA-5 | Partly fixed · `8d29d14c` | Row context-menu and action-bar code is copied across four views Services and Usage keep their routed-row-first menu owner, which `*MenuRoutingCharacterizationTests` require. |
| WinMon | P2 | WA-6 | Fixed · `8258c628` | Ask AI is a self-contained feature living inside MainWindow |
| WinMon | P3 | WA-7 | Fixed · `1b2840f3` | CpuGraph scans the whole retained history on every render |
| WinMon | P3 | WA-8 | Fixed · `28bf381e` | Per-tick code re-applies unchanged resource references |
| WinMon | P3 | WA-9 | Fixed · `c01b2f2b` | `Strings.Format` allocates an argument array on every call |
| WinMon | P3 | WA-10 | Fixed · `1b2840f3` | CpuGraph keeps a test-only member and two forwarders |
| WinMon | P3 | WA-11 | Fixed · `3dd6763a` | RepositoryUrl assembly metadata is emitted twice |
| WinMon | P3 | WA-12 | Fixed · `08db5b9e` | The network and sensor installer entry points are copied |
| WinMon | P3 | WA-13 | Fixed · `ef72a5a3` | Service toggle handlers in Settings are copied four times |
| WinMon | P3 | WA-14 | Fixed · `d3aa4e98` | The `NetworkMonitoringSettings` control is dead |
| WinMon | P3 | WA-15 | Fixed · `3321b955` | `HardwareInfoReader` overrides the reader through a weak table |
| WinMon | P3 | WA-16 | Fixed · `c8398e91` | The diagnostic dispatch passes eight mutually exclusive booleans |
| WinMon | P3 | WA-17 | Fixed · `9fb2c5e9` | Each benchmark page has its own Copy handler and chart text helper |
| WinMon | P3 | WA-18 | Fixed · `b29addf8` | Duplicate helpers inside the `WindowDiagnostics` partial class |
| WinMon.Cli | P2 | CLI-1 | Fixed · `08fa23b6` | Service filtering and sorting is implemented three times, and the MCP copy has drifted |
| WinMon.Cli | P2 | CLI-2 | Fixed · `299ef19d` | Incident collection rules are duplicated between the CLI and MCP |
| WinMon.Cli | P3 | CLI-3 | Fixed · `a2329f62` | Crash projection, hex formatting and exception names are duplicated |
| WinMon.Cli | P3 | CLI-4 | Fixed · `7301dac2` | TCP state text is copied from the desktop and held in step by a test |
| WinMon.Cli | P3 | CLI-5 | Fixed · `351dc321` | Three different ways to build a bounded integer option |
| WinMon.Cli | P3 | CLI-6 | Fixed · `b8634c6d` | Two parsers for the same traffic state string |
| WinMon.Cli | P3 | CLI-7 | Fixed · `ab5aa673` | Interactive monitor parameters and members exist only for tests |
| WinMon.Cli | P3 | CLI-8 | Fixed · `56c3c623` | An unreachable catch, ignored parameters and pass-through helpers |
| WinMon.Cli | P3 | CLI-9 | Fixed · `520b3095` | The fit-and-pad helper is written twice |
| WinMon.Cli | P3 | CLI-10 | Fixed · `c88af1eb` | Package references duplicate those of MonCore.Terminal |
| WinMon.Mcp | P2 | MCP-1 | Fixed · `adb3f466` | `get_rolling_usage` throws on a corrupt archive instead of reporting "unavailable" |
| WinMon.Mcp | P3 | MCP-2 | Partly fixed · `9cbaf218` | The busy-slot block is repeated in 14 tools Seven tools keep their own slot handling because a worker releases the slot or the busy reply differs. |
| WinMon.Mcp | P3 | MCP-3 | Fixed · `44638ccd` | The frame-wait loop is copied four times |
| WinMon.Mcp | P3 | MCP-4 | Fixed · `06cdb5f1` | The usage privacy filter is written three times |
| WinMon.Mcp | P3 | MCP-5 | Fixed · `a02df5af` | Incident file reads ignore cancellation and keep the slot busy |
| WinMon.Mcp | P3 | MCP-6 | Fixed · `d96e8e7b` | A string-based identity check duplicates the typed Headless check |
| WinMon.Mcp | P3 | MCP-7 | Fixed · `c88af1eb` | ModelContextProtocol is referenced twice |
| WinMon.NetworkService | P2 | NS-1 | Fixed · `a1cf4fa0` | `ServicePolicy` is a test-only pass-through facade |
| WinMon.NetworkService | P2 | NS-2 | Fixed · `b4a2ded0` | The network and sensor service hosts are copies that have drifted |
| WinMon.NetworkService | P2 | NS-3 | Fixed · `afe41cd5` | The pipe accept loop and rate limits are duplicated, with different overflow behaviour |
| WinMon.NetworkService | P3 | NS-4 | Fixed · `94f6530b` | Each process probe allocates 64 KB |
| WinMon.NetworkService | P3 | NS-5 | Fixed · `460ca409` | The traffic ledger allocates a `Bytes` object per second per flow |
| WinMon.NetworkService | P3 | NS-6 | Fixed · `9c06ce22` | The return value of `ProcessBatch` is never used |
| WinMon.NetworkSetup | P2 | NU-1 | Fixed · `e7442163` | A null token on the setup pipe crashes the elevated helper instead of being rejected |
| WinMon.NetworkSetup | P2 | NU-2 | Fixed · `7027cd7c` | Nine `#if` ladders restate service identity values the helpers already link |
| WinMon.NetworkSetup | P3 | NU-3 | Fixed · `a307999d` | `ProtectFile` rebuilds the ACL that `ProtectedInstallation.FileSecurity()` returns |
| WinMon.NetworkSetup | P3 | NU-4 | Fixed · `57d32649` | `Main` has two identical catch blocks |
| WinMon.SensorService | P3 | SS-1 | Fixed · `8917792e` | Async lambdas inside `Task.Run`, and a third copy of `RunOperationAsync` |
| WinMon.CollectionService | P3 | CS-1 | Fixed · `02cc0ce6` | A lock guards state that only one flow touches, and every poll copies a dictionary |
| WinMon.CollectionSetup | P3 | CU-1 | Fixed · `fb717138` | The three setup project files repeat their AOT, security and link settings |
| WinMon.CollectionSetup | P3 | CU-2 | Fixed · `fc8a78ff` | The shipping elevated helper still recovers a developer-only collector layout |
| WinMon.NetworkProbe | P3 | NP-1 | Fixed · `19ed8187` | A multi-process lifetime ledger that only ever tracks one process |
| WinMon.Performance | P2 | PF-1 | Partly fixed · `f17e2abc` | The measurement loop is pasted six times, and the copies measure differently `HistoryLayout.cs` keeps its wall-clock timing, so its numbers stay comparable with its own history. |
| WinMon.Performance | P3 | PF-2 | Fixed · `4bce1ac3` | The benchmark does not treat warnings as errors |
| Consumer | P3 | CN-1 | Fixed · `c1417fe4` | The consumer and its checked-in feed are stale, and no script uses them |
| MonCore.Tests | P2 | MCT-1 | Fixed · `f94c21b8` | File-persistence tests are not tagged Integration |
| MonCore.Tests | P3 | MCT-2 | Fixed · `1755f808` | Older RestartHistory tests duplicate stricter ones |
| MonCore.Windows.Tests | P2 | MWT-1 | Fixed · `1005b785` | Private members are bound by string reflection despite `InternalsVisibleTo` |
| MonCore.Windows.Tests | P2 | MWT-2 | Fixed · `8a8d27b4` | Two copies of the same manual clock and timer |
| MonCore.Windows.Tests | P2 | MWT-3 | Fixed · `a5dc0417` | Native pipe, process and file tests run in the Unit scope |
| MonCore.Windows.Tests | P3 | MWT-4 | Fixed · `29f30949` | `ServiceIntegrationTests` repeats existing tests and is misnamed |
| MonCore.Headless.Tests | P3 | MHT-1 | Fixed · `b26c78c9` | Three near-identical frame-source fakes, one with a counter nothing reads |
| MonCore.Headless.Tests | P3 | MHT-2 | Fixed · `b26c78c9` | Two `TerminalText` tests duplicate a stronger one |
| MonCore.Headless.Tests | P3 | MHT-3 | Fixed · `b26c78c9` | The idle-restart test waits a fixed 100 ms on a timer |
| MonCore.Headless.Tests | P3 | MHT-4 | Fixed · `c88af1eb` | Redundant ModelContextProtocol reference |
| WinMon.Tests | P1 | WT-1 | Fixed · `1d545415` | More than half of the runtime tests the smoke harness itself |
| WinMon.Tests | P2 | WT-2 | Fixed · `1d545415` | Tests bind to compiler-generated closure and lambda names |
| WinMon.Tests | P2 | WT-3 | Partly fixed · `865c0390`, `24f45a85` | Private reflection where AGENTS.md asks for internal members 34 `ui.Field(...)` sites (update, hotkey and position fields) and four private-method calls remain; they need about 15 more named members. |
| WinMon.Tests | P2 | WT-4 | Fixed · `24f45a85` | 27 fixtures copy the MainWindow setup that `UpdateUi` provides |
| WinMon.Tests | P2 | WT-5 | Fixed · `24f45a85` | Dispatcher-pump helpers are copied about 20 times, four without a timeout |
| WinMon.Tests | P3 | WT-6 | Fixed · `24f45a85` | Tree walkers are copied 28 times |
| WinMon.Tests | P3 | WT-7 | Fixed · `00c4283c` | Manifest verification tests repeat the shared characterization |
| WinMon.Tests | P3 | WT-8 | Fixed · `1137e185` | An unused binary fixture |
| WinMon.Tests | P3 | WT-9 | Fixed · `358d26ff` | The largest test project does not treat warnings as errors |
| WinMon.Tests | P3 | WT-10 | Fixed · `29ba2f35` | A one-second sleep for an assertion that accepts null |
| tests/Shared (linked sources) | P2 | SH-1 | Fixed · `547c2aba` | Two fake GitHub-release harnesses with overlapping cases |
| tests/Shared (linked sources) | P3 | SH-2 | Fixed · `1ec52213` | Store builds run the same assertion 43 times |
| tests/Shared (linked sources) | P3 | SH-3 | Fixed · `135096e3` | Private reflection into the setup brokers |
| WinMon.Cli.Tests | P2 | CT-1 | Fixed · `d9c574fa` | Opaque SHA-256 fingerprints for 98 views and 200 key groups |
| WinMon.Mcp.Tests | P2 | MT-1 | Fixed · `8e1efaa2` | The query test harness is copied into four files |
| WinMon.Mcp.Tests | P3 | MT-2 | Fixed · `e4a80ef8` | Tests pin `NullReferenceException` for `null!` inputs |
| WinMon.NetworkService.Tests | P2 | NST-1 | Fixed · `049a12df` | About 15 private collector members are reached by reflection |
| WinMon.NetworkService.Tests | P3 | NST-2 | Fixed · `e11f1e5f` | A second ownership fixture and probe fake |
| WinMon.NetworkService.Tests | P3 | NST-3 | Fixed · `049a12df` | Tests pin `NullReferenceException` for a null event or address |
| WinMon.NetworkSetup.Tests | P2 | NUT-1 | Fixed · `e1cd8f02` | Package reflection and the all-throwing host are copied |
| WinMon.NetworkSetup.Tests | P2 | NUT-2 | Fixed · `886162c9` | Pipe handshake tests duplicate in-memory tests of the same method |
| WinMon.NetworkSetup.Tests | P3 | NUT-3 | Partly fixed · `51e63725` | Seventeen private members are bound by string reflection Two reflection uses remain: private `LogDirectories` methods and the `NetworkSetupPackage` constructor, both in MonCore.Windows. |
| WinMon.NetworkSetup.Tests | P3 | NUT-4 | Fixed · `54e087a1` | Tests pin runtime-generated exception details |
| WinMon.NetworkProbe.Tests | P3 | NPT-1 | Fixed · `049a12df`, `8991f93c` | The synthetic TraceEvent fixture duplicates NetworkService.Tests |
| WinMon.NetworkProbe.Tests | P3 | NPT-2 | Fixed · `8991f93c` | A test pins an NRE for a null event |
| WinMon.SensorService.Tests | P3 | SST-1 | Fixed · `2ce94e23` | Fixed sleeps stand in for watchdog conditions |
| WinMon.SensorSetup.Tests | P3 | SUT-1 | Fixed · `dd0b6ca8` | Seven linked test files exercise no sensor-specific code |
| WinMon.CollectionSetup.Tests | P2 | CUT-1 | Fixed · `e1cd8f02` | Partial setup hosts fall back to real SCM, registry and ACL operations |
| Installers (packaging) | P3 | IN-1 | Fixed · `4716fcfe` | Three Inno scripts repeat the downgrade, conflict and PATH-removal code |

Commits that cover more than one finding, because the findings changed the same hunks: `2da428c1`, `a7ce6d21`, `0d9ef614`, `494e2333`, `9c06ce22`, `049a12df`, `8991f93c`, `a307999d`, `886162c9`, `dd0b6ca8`, `c88af1eb`, `299ef19d`, `135096e3`, `547c2aba`, `1b2840f3`, `24f45a85`, `1d545415`, `b26c78c9`. Docs that describe several findings are in `b26c87b7`.

### Behaviour changes

- Connections shows a row for an app with traffic but no open endpoints (WA-1).
- The Sensor service disconnects a ninth client immediately, like the Network service, and both services allow 15 seconds to stop the listener and 15 more for the collector (NS-2, NS-3).
- A malformed archive now reports `InvalidDataException` from every gzip JSON reader, and MCP `get_rolling_usage` reports a corrupt file as unavailable instead of failing (MC-2, MCP-1).
- MCP `list_services` trims its filter and ignores case in display names (CLI-1). MCP incident watches carry lead frames across recurring captures as the CLI does (CLI-2).
- The shared packages lost `IHeadlessCollectorProvider.Capabilities` and the committed Usage and saved-incident provider readers; the packages' other consumers use none of them (MH-1). `TerminalCommandSupport.Count` gained an optional parameter, which is source compatible but not binary compatible.
- Developer installs marked `unsigned-local-test.txt` are no longer repaired in place (CU-2). This machine's installed collector was already migrated.

### Focused builds and tests

Builds of `WinMon.sln`, the benchmark and the Store app passed with 0 warnings. These focused runs passed:

| Project | Scope | Passed |
|---|---|---:|
| MonCore.Tests | Unit | 1,392 |
| MonCore.Windows.Tests | Unit | 1,034 |
| MonCore.Headless.Tests | All | 57 |
| WinMon.NetworkService.Tests | Unit | 259 |
| WinMon.SensorService.Tests | All | 68 |
| WinMon.NetworkProbe.Tests | All | 63 |
| WinMon.NetworkSetup.Tests | Unit | 147 |
| WinMon.SensorSetup.Tests | Unit | 119 |
| WinMon.CollectionSetup.Tests | Unit | 76 |
| WinMon.Cli.Tests | Unit | 1,300 |
| WinMon.Mcp.Tests | Unit | 1,224 |
| WinMon.Tests | 58 edited fixtures and `MainWindowWorkflowCharacterizationTests` | 2,181 |
| WinMon.Tests | Connections fixtures after `22eef9b3` | 171 |
| WinMon.Tests | Setup, update, Settings, hardware info, benchmark and stress fixtures on the committed tree | 596 |
| WinMon.Tests | Connections, Services, Usage, startup, readout, compact, chart, gauge, string resource and Ask AI fixtures on the committed tree | 829 of 830 |

Three WinMon.Tests cases fail the same way on `b8256d1f` and are not caused by these fixes: `AskAiMultiStepTests.AskAiKeepsCollectedReadingsWhenALaterRoundFails` (both cases) and `TemperatureChartTests.HistoryHidesTemperatureChartChoicesWhenServiceIsDisabledAndPreservesReadings`. The fixers also ran Integration scopes, `-Store` builds and tests for update and Settings code, and the `feature`, `connections`, `compact`, `services`, `memory-speed`, `disk-speed`, `stress` and `network-speed` smoke modes in their own trees.

Not run: the full suite, `-Smoke all` (WT-1 relies on smoke modes for the harness's own rules), elevated tests, a real elevated setup and `Test-InstallerMigration.ps1`.

### Performance

See [the performance history](../PERFORMANCE-HISTORY.md#third-ponytail-audit-fixes-december-21-2026). Pixel hashes matched. Compact mode is 18% faster. The Connections executable frames allocate 120–170 KB more per frame through the shared query; time is unchanged within noise.

## December 21 follow-up audit

All seven findings from the follow-up audit (an earlier version of `ponytail-audit.md`, kept in Git) were implemented in separate commits. Each was revalidated against `04544376` before editing. The focused runs passed 82 NUnit tests and covered the changed probe, benchmark and installer paths.

| Finding | Priority | Commit | Revalidation and resolution | Focused verification |
|---|---|---|---|---|
| PTA-2026-01 | P2 | `a2f729ad` | The Ask AI query still scanned every matched process for each endpoint. Index candidates by PID and preserve all creation-time rules. | `AiAppPortsTests` passed 9 tests, including repeated PIDs, missing ticks and 2,000 unrelated endpoints. |
| PTA-2026-02 | P2 | `7161dd6c` | The passive probe fixture still rebuilt the snapshot from private fields. Call the accounting callback and real snapshot projection through the existing friend assembly. | The combined probe run passed 55 tests, including passive accounting, concurrent callbacks and missing-session behavior. |
| PTA-2026-03 | P3 | `ac3f1bb1` | Text projection still copied and filtered clean names. Return clean strings directly and preserve the truncation, surrogate and control-character rules. | `TransportBoundaryTests` passed 18 tests. |
| PTA-2026-04 | P3 | `ef2fc4b4` | The file-based probe still queried processor power for each clock column. Sample power and the PDH performance counter once per CSV row. | Two-second idle and idle/load runs produced the expected CSV columns and clock readings. The host lacked the PDH processor-performance counter, so its derived column was checked for blank output. |
| PTA-2026-05 | P3 | `4d645178` | The worker, parent and test fixture still decoded scenario names separately. Use one workload table and explicit expected bytes in the test fixture. | The same 55-test probe run covered scenario names, order, worker commands, TCP and UDP loopback and phase totals. |
| PTA-2026-06 | P3 | `7682f144` | The detached chart run still created the dashboard and generated 600 unused frames. Apply the startup palette and render the detached graph before the dashboard and collector are created. | Release build passed. All seven cases matched the baseline raw pixels and PNGs. Five runs per harness measured median whole-run time of 12.415 s before and 8.196 s after. |
| PTA-2026-07 | P3 | `2a0f6c4f` | The three installers still had identical directory checks. Share them through an Inno include and stage it in the compiler fixtures. | All three installers compiled. Desktop passed eight compiler configurations and 19 simulated service scenarios. The separate uninstall harness passed. |

### Reproduction

Each filtered NUnit run had zero failures and zero skips. `NuGetAudit=false` was passed for these local restores because vulnerability feeds were unreachable. The test project options were confined to the invocations.

```powershell
dotnet test tests/WinMon.Tests/WinMon.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~AiAppPortsTests' -- NUnit.ExplicitMode=None
dotnet test tests/MonCore.Headless.Tests/MonCore.Headless.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --artifacts-path artifacts/ponytail-2026/mcp --filter 'FullyQualifiedName~TransportBoundaryTests' -- NUnit.ExplicitMode=None
dotnet test tests/WinMon.NetworkProbe.Tests/WinMon.NetworkProbe.Tests.csproj -c Release -m:1 -p:UseSharedCompilation=false -p:NuGetAudit=false --filter 'FullyQualifiedName~NetworkCaptureAccountingCharacterizationTests|FullyQualifiedName~ProbeResultTests|FullyQualifiedName~SocketWorkloadTests|FullyQualifiedName~WorkerEntryCharacterizationTests' -- NUnit.ExplicitMode=None
dotnet run tools/TemperatureProbe.cs -m:1 -p:UseSharedCompilation=false -- 2 --no-load
dotnet run tools/TemperatureProbe.cs -m:1 -p:UseSharedCompilation=false -- 2
pwsh -NoProfile -File tools/Test-InstallerServices.ps1
pwsh -NoProfile -File tools/Test-ServiceUninstall.ps1
```

The CLI and MCP compile checks used Inno Setup 6.7.3 with temporary payloads under `artifacts/ponytail-2026/installer-compile`. The migration fixture's include staging was updated alongside the service and uninstall fixtures. Real migration, service installation and privileged ETW capture were outside this focused run.

The WPF benchmark comparison used the old and new `WinMon.Performance` executables with the same `WinMon.dll` and `--metric-brush-only --without-logging`. Matching scenario IDs, draw counts, raw pixels and PNG bytes verified that moving startup did not change the chart workload. The initial image comparison identified a network-scale label that used the application palette. The detached path now applies the normal startup palette before rendering. Paired results are in the [performance history](../PERFORMANCE-HISTORY.md).

## Original audit remediation

### Executive summary

All **9 original findings are fixed and committed**. The audit inventory contains 31 .NET projects and four additional packaging targets. Eight projects or targets owned findings. The other 27 were reconciled against the audit checklist and required no changes.

| Priority | Original | Fixed | Remaining |
|---|---:|---:|---:|
| P1 | 0 | 0 | 0 |
| P2 | 5 | 5 | 0 |
| P3 | 4 | 4 | 0 |
| Total | 9 | 9 | 0 |

Remediation began from `44ad760d` with `docs/audits/ponytail-audit.md` as the source checklist. Each fix was revalidated against the checkout. Builds and tests were limited to the changed archive, MCP, WPF fixture, probe, and installer paths.

### Finding checklist and commits

| Project | Priority | ID | Status and commit | Resolution |
|---|---|---|---|---|
| MonCore | P2 | PTA-001 | Fixed · `00334cb8` | Stream trend and rolling archives through the existing byte limits into the JSON reader. |
| MonCore | P2 | PTA-002 | Fixed · `00334cb8` | Accumulate rolling usage by case-insensitive app key in one pass. Verify first-key casing, latest display metadata, totals, and coverage. |
| WinMon.Mcp | P2 | PTA-003 | Fixed · `720538c7` | Use `HeadlessRuntime` directly in the tools. Keep Windows composition and hosted lifecycle in `SamplingOwner`. |
| WinMon.AppExitHost | P2 | PTA-005 | Fixed · `4cf61108` | Construct the isolated window and invoke diagnostic runners through typed internal access. |
| WinMon.Tests | P2 | PTA-006 | Fixed · `c921725a` | Replace private reflection in the tool-window and network-initialization fixtures with typed calls and cohesive setup. |
| WinMon | P3 | PTA-004 | Fixed · `24f4d562` | Share the ACL-protected staging and exclusive file creation for network, collection, and sensor setup assets. |
| CpuTemperatureProbe | P3 | PTA-007 | Fixed · `5f775905` | Reuse one current-process instance throughout sampling and retain process state refresh. |
| WinMon.NetworkProbe | P3 | PTA-008 | Fixed · `553a29d8` | Start the asynchronous TCP receive directly and await it after sending. |
| WinMon desktop installer | P3 | PTA-009 | Fixed · `336e804e` | Share one three-component version comparison across the desktop, CLI, and MCP installers and copy the include into staged test builds. |

### Project summary

| Project | Original | Fixed | Already Resolved | Not Justified | Blocked |
|---|---:|---:|---:|---:|---:|
| Consumer | 0 | 0 | 0 | 0 | 0 |
| MonCore.Headless | 0 | 0 | 0 | 0 | 0 |
| MonCore.Mcp | 0 | 0 | 0 | 0 | 0 |
| MonCore.Terminal | 0 | 0 | 0 | 0 | 0 |
| MonCore.Windows | 0 | 0 | 0 | 0 | 0 |
| MonCore | 2 | 2 | 0 | 0 | 0 |
| WinMon.Cli | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionService | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon.Mcp | 1 | 1 | 0 | 0 | 0 |
| WinMon.NetworkService | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorService | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorSetup | 0 | 0 | 0 | 0 | 0 |
| WinMon | 1 | 1 | 0 | 0 | 0 |
| MonCore.Headless.Tests | 0 | 0 | 0 | 0 | 0 |
| MonCore.Tests | 0 | 0 | 0 | 0 | 0 |
| MonCore.Windows.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.AppExitHost | 1 | 1 | 0 | 0 | 0 |
| WinMon.Cli.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.CollectionSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.Mcp.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkProbe.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkService.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.NetworkSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorService.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.SensorSetup.Tests | 0 | 0 | 0 | 0 | 0 |
| WinMon.Tests | 1 | 1 | 0 | 0 | 0 |
| CpuTemperatureProbe | 1 | 1 | 0 | 0 | 0 |
| WinMon.NetworkProbe | 1 | 1 | 0 | 0 | 0 |
| WinMon.Performance | 0 | 0 | 0 | 0 | 0 |
| WinMon desktop installer | 1 | 1 | 0 | 0 | 0 |
| WinMon CLI installer | 0 | 0 | 0 | 0 | 0 |
| WinMon MCP installer | 0 | 0 | 0 | 0 | 0 |
| WinMon MSIX | 0 | 0 | 0 | 0 | 0 |
| **Total** | **9** | **9** | **0** | **0** | **0** |

### Focused builds and tests

| Scope | Build or test selection | Result |
|---|---|---|
| MonCore | Release build through `MonCore.Tests`. Filtered `RollingUsageArchiveTests`, `ResourceTrendArchiveTests`, and `ResourceTrendCheckpointTests`. | 79 passed. Included the mixed-case app key regression and existing archive-limit and compatibility tests. An initial sandboxed restore could not reach NuGet advisory data. The retry with network access completed. |
| WinMon.Mcp | Built `WinMon.Mcp.Tests` and its server dependency. Filtered sampling ownership, diagnostics, response budgeting, stdio, and performance sampling. Then filtered connection, process, service, traffic, performance history, and archive query fixtures. | 165 and 308 passed, including real stdio startup and shutdown. |
| WinMon, WinMon.AppExitHost, WinMon.Tests | Built WinMon and the affected WPF test projects. Filtered setup brokers and batch setup, collection installer and request handling, child diagnostics, tool-window state, and network initialization. | 87 passed. A final run restricted to the edited child-host, tool-window, and network-initialization fixtures passed 25. Earlier builds stopped before test discovery while the child-host migration was incomplete. The final builds completed with zero warnings and errors. |
| CpuTemperatureProbe | Release build and `--samples 0` / `--samples 1` smoke. | Build passed. Invalid arguments produced the expected usage error. One sample produced valid JSON but had no sensor reading and returned the expected exit code 4. |
| WinMon.NetworkProbe | Release build through `WinMon.NetworkProbe.Tests` and loopback `tcp4-short` worker smoke. | 72 passed. The worker sent and received exactly 131,072 payload bytes and exited successfully. |
| WinMon installers | Inno Setup 6.7.3 compiled all three actual scripts with disposable payloads and their required defines. A standalone Pascal Script fixture exercised version comparison. | All three compiled. Seven comparison cases passed, covering upgrade, repair, three downgrade levels, invalid input, and the ignored fourth component. |
| Staged desktop installer harnesses | `Test-InstallerServices.ps1` and `Test-ServiceUninstall.ps1`. | Eight option combinations compiled, 19 orchestration cases passed, and the isolated uninstall fixture passed. |

The probe builds used `NuGetAudit=false` because advisory-feed access failed in the environment. The first attempt at the installer validation command omitted mandatory defines. The corrected command compiled all three targets. No full repository test suite was run.

### Maintainability and performance

- MonCore removes both full decoded staging buffers while preserving the decoded-byte limits, cancellation, and validation. The rolling query now keeps aggregate state per distinct app.
- A populated .NET Release probe compared the initial and final MonCore builds. Rolling query allocations fell from **17,162,320 B to 179,336 B** and median time from **58.925 ms to 21.069 ms** on 737,280 stored app-minute totals. Rolling archive load allocations fell from **522,396,376 B to 254,701,248 B**. Trend load allocations fell from **5,901,464 B to 3,936,144 B** on 1,440 populated buckets. The recorded numbers use verified populated fixtures. [Measurement details](../PERFORMANCE-HISTORY.md)
- The MCP host has 12 fewer forwarding members. The three migrated WPF fixture files call typed APIs, giving the compiler responsibility for signature checks that were previously deferred to runtime. The packaging and setup changes each give duplicate code one owner.
- The CPU probe creates at most one current-process wrapper per invocation. The TCP probe avoids one explicit thread-pool dispatch per transfer. Probe timing effects were not quantified.

### Outstanding findings and remaining risks

There are zero outstanding findings and no blocked remediations. Signed clean-machine install and repair, physical sensor readings, and elevated ETW capture remain outside the focused verification. Disposable installer and broker fixtures covered compilation and the affected orchestration. The Windows temperature host exercised the unavailable-reading path. The original audit file remains as the pre-existing untracked input. The concurrent diagnostic commit `22e11aac` was preserved separately.
