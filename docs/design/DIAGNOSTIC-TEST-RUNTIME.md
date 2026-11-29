# WPF diagnostic test runtime

The native diagnostic commands exercise live sampling, window recovery, image capture, and file output. A full diagnostic run gives one end-to-end check of each workflow. Failure cases target the state and output that can fail.

- Auto Capture runs the same History and Settings interactions, report writes, and shutdown code for success and lock failures. Lock tests render the affected image through the real capture path and verify that the existing file and window cleanup survive the failed write. The full success test still renders and decodes the gallery.
- Main and Profile tests advance their fixed observation and warmup intervals with a test clock. Main still waits for the synthetic sampler to publish actual records before advancing the sample and snapshot checks. The smoke command uses real elapsed time to measure the application.
- Position tests advance the diagnostic waits and trigger the real native recovery handler at the recovery boundary. A separate real-timer test exercises the dispatcher schedule, its restart on a second notification, the native position, and the final PNG.

The implementation kept the existing diagnostic entry points and output formats. The focused Auto Capture cases still run the surrounding layout and window interactions so that lock tests reach the production cleanup paths. They skip rendering and encoding unrelated images.

## Follow-up

- The Disk tests advance the diagnostic clock after the fixture publishes a sample for the selected drive. The fault cases still inject their mismatches after publication and write or lock the real output files. The native Full smoke retains both three-second sampling windows.
- The Main diagnostic waits for a sampler publication after hiding or minimizing the window, with the original two-second budget. The UI-stall check blocks the dispatcher for 3.5 seconds, drains the queued samples, and waits for enough records and a new publication after dispatch resumes. It retains the 1.5-second post-stall budget and checks the captured cadence and gaps.
- The Auto Capture, Connections, and Services workflow tests render WPF content directly. The native smoke commands still compose their full galleries. The suite keeps the native frame and activation failure cases, a locked History image through the native-or-fallback path, and direct assertions for the native and fallback filenames and notes.
- Language image failures still go through the preceding saves and check both the persisted choice and in-memory restoration. Those cases render only the locked image. The complete localization workflow still writes and decodes all four images.
- Keyboard cases that exercise routing without showing a window use the real XAML bindings with lighter setup. Cases that exercise focus, layout, or event ordering keep the themed fixture.

The follow-up kept the full native galleries in smoke and made the normal content checks independent of desktop focus. The keyboard profile showed that routing-only setup offered little further savings, so those cases still construct independent windows.

## Targeted workflow checks

- The Main characterization checks that it calls Feature once with the caller's destination and token and awaits the Feature report before moving to Disk. The Feature characterization exercises a real English-to-German Settings save and waits for preference restoration before the report appears. The dedicated localization test covers every language, and native Feature and Full smoke run the complete gallery.
- Each stale-language case exercises the same save, validator, and restoration path. One case keeps the real modal save and the others supply the accepted setting directly. The locked-image cases start from the persisted previous language and run the real modal save for the affected image. The complete walkthrough still exercises the entire sequence, and late cancellation still crosses multiple saves.
- Disk requests a frame from the owned sampler after changing the target. The sampler reads the new options and publishes through the same queue and drain. The Main characterization still uses the timed sampler to check background recording and UI stalls.
- The session-end deadline test expires the wait at the existing three-second budget while its predecessor remains pending. The real preference and trend writes still run. Production retains the synchronous wait.

The Ctrl+F profile found the cost in showing the window. Preparing collapsed state before showing it failed the native focus assertions, so the original setup and all 32 cases remain.

The action-drawer diagnostic waits for the final phase of each real WPF animation. When Windows disables animations, the layout settles immediately. The diagnostic still checks both layouts and captures the open drawer and the collapsed drawer in Dark and Light.
