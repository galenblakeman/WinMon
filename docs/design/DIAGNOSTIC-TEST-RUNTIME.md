# WPF diagnostic test runtime

The native diagnostic commands exercise live sampling, window recovery, image capture, and file output. A full diagnostic run gives one end-to-end check of each workflow. Failure cases target the state and output that can fail.

- Auto Capture runs the same History and Settings interactions, report writes, and shutdown code for success and lock failures. Lock tests render the affected image through the real capture path and verify that the existing file and window cleanup survive the failed write. The full success test still renders and decodes the gallery.
- Main and Profile tests advance their fixed observation and warmup intervals with a test clock. Main still waits for the synthetic sampler to publish actual records before advancing the sample and snapshot checks. The smoke command uses real elapsed time to measure the application.
- Position tests advance the diagnostic waits and trigger the real native recovery handler at the recovery boundary. A separate real-timer test exercises the dispatcher schedule, its restart on a second notification, the native position, and the final PNG.

The implementation kept the existing diagnostic entry points and output formats. The focused Auto Capture cases still run the surrounding layout and window interactions so that lock tests reach the production cleanup paths. They skip rendering and encoding unrelated images.
