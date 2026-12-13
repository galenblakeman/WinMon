# Sustained collection checkpoint comparison

December 12, 2026, Windows, Release, .NET SDK 10.0.405, `net10.0-windows`.

The baseline is `deaf7858`. Its frozen MonCore binary is SHA-256 `67F26890F0ED5EFC7ADEE5B0CB04FECBF2A075135AAB94B34EAFC4FD34ADAB0D`. The candidate reuses immutable minute snapshots and their validated UTF-8 encodings, using source-generated serialization and bounded batching for new buckets. The service's compression level and all collection/checkpoint intervals remain unchanged.

| Pair | Baseline CPU | Candidate CPU | CPU-rate reduction | Baseline allocation | Candidate allocation | Allocation-rate reduction |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 1 | 6,515.625 ms | 4,859.375 ms | 25.416% | 554,150,656 B | 242,981,224 B | 56.150% |
| 2 | 6,484.375 ms | 4,687.500 ms | 27.705% | 554,926,768 B | 242,579,112 B | 56.283% |

Each window lasted slightly over 900 seconds and produced 449 native observations. Reductions use rates per elapsed second, including final recorder flushes. Both pairs independently exceed the 25% CPU and allocation-rate goal. [summary.json](summary.json) retains exact rates, coverage and file-validation evidence; the four adjacent run JSON files retain every observation's sampling duration, allocation, resource-availability flags and gap marker.

The runs executed sequentially as baseline, candidate, candidate, baseline, under `NT SERVICE\WinMonCollection`, SID `S-1-5-80-3664829891-3209951180-783559282-1858867247-265989227`, in session 0. A one-time elevated bootstrap duplicated the running collector's token to launch isolated benchmark children. It did not replace, stop or reconfigure the installed service. The production `CollectionArchiveSession`, recorders and native trend sampler were compiled into the local harness. SCM activation, authorization-policy startup and sampler disposal after the measurement are outside the timed region.

Every process prepared 1,800 two-second resource-only observations and 10,080 fully observed minute buckets, then released the fixture models and collected garbage before the timed session loaded its histories. Serializer metadata was warmed by preparation. Timing includes session loading/restoration, live sampling, periodic checkpoint work and final recorder flushes. Histories and outputs were isolated per process. CPU is `Process.TotalProcessorTime`; managed allocation is `GC.GetTotalAllocatedBytes`, not retained heap. Earlier exploratory measurements retained seed models or used different serialization experiments and are excluded from this comparison.

All four runs had 448 CPU/network readings, 449 memory readings, one startup gap and zero process records. Disk and GPU counters were unavailable throughout under this account on this machine. Coverage and sampling were unchanged in the candidate; these results do not establish availability or the same speedup on other machines or under an account with additional counters.

The frozen baseline reader successfully loaded every resulting file. Recent histories retained 1,795 ordered resource-only observations spanning just under 3,600 monotonic seconds, with one gap and no process entries. The small startup gap accounts for the observation-count difference from the seed. Minute archives retained 10,080–10,081 buckets covering seven days with the existing partial-minute boundary allowance; observed coverage never exceeded 60 seconds per bucket. Every final health file reported no checkpoint failure.

Final working set was 99.94/104.09 MB for the baselines and 97.53/100.36 MB for the candidates. These endpoint values are not peak/private memory measurements. Caching retains immutable model/UTF-8 data longer, bounded by retained snapshots; weak keys allow abandoned buckets to be collected, covered by a regression test. The minute archives were 2.466–2.468 MB and recent files 141–144 KB. There is no measured disk-size increase from this change and no claim of reduced physical disk writes. Formats, encoded/decoded size bounds, retention and checkpoint intervals are unchanged.

Local harness sources, input hash manifest, source snapshots, exploratory results and cleanup audit remain under `artifacts/collection-service-loop/`. The cleanup audit verified all diagnostic tasks were absent, benchmark children exited, temporary service-account folder grants were removed, and the original installed collector remained running as the same account and PID.

Focused verification passed 366 portable history/archive tests, 34 Windows collection tests and 214 desktop/background-history/boundary tests (614 total), with warnings treated as errors. The capture gallery's first native-window attempt reached its timeout; its isolated retry passed all 96 renders. Dark CPU and light network seven-day history images from the successful retry were inspected. Verification evidence is under `artifacts/verify/20261212-192156-317-desktop/`, `20261212-192202-017-desktop/`, `20261212-192212-636-desktop/` and the successful smoke retry `20261212-192511-621-desktop/`. Full unfiltered solution verification was not run; iteration used the requested focused checks.
