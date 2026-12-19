# Guided tour

**Help → Guided tour** exposes a four-step Basics tour above individual topics for Gauges, Charts, History, Automatic captures, and Activity tables. The steps use live data and actual controls. A callout highlights its target and moves with it as the window lays out. A new WinMon session can start the tour before enough history is available to find a peak.

The Basics path reads the CPU gauge, changes the chart range, ranks the Processes table, and visits History. Topic tours cover gauge style and peak window, longer trends and saved incidents, activity tabs and filters, and a practice capture rule. The Charts tour uses the chart dropdown to compare Overlay, Heatmap, and Focus: CPU on existing data before covering time range and pausing. Each step can be read aloud with the installed Windows speech voice. Speech stops when advancing or closing.

The tour snapshots appearance, chart and table preferences and restores them by default. Keep changes adopts the adjusted preferences for WinMon’s regular save lifecycle. Activity navigation, search, panel layout and paused state are restored independently. Preview values are stripped from unrelated settings writes while a tour is open. The capture rule editor uses the existing threshold and duration validator and ends with a read-only review. It never applies the practice rule.

## What landed

The native WPF callout follows the selected mockup. It draws an outline and a short connector to the control where there is room. The layout can shift the card to keep it in the window. Gauge configuration and capture practice use fields inside the callout, so they work without opening the full Preferences dialog. The feature smoke exercises the submenu, step navigation, restoring and keeping adjustments, and rejecting invalid practice rules.

Each tour starts playback automatically and places the pause and resume controls on the left of the callout. It pauses on interaction with the dashboard, History, or an inline editor. Chart playback selects the existing chart dropdown entries. Playback uses a short reading interval or waits for local narration to complete, and stops at the final step, the capture rule editor, or the manual Pause view exercise. Its view adjustments use the same Keep changes prompt as the manual tour.

Focused WPF regression tests cover restoring the view, retaining chosen adjustments, and returning a pre-existing History window to its original mode. They also cover closing a tour-owned History window and launching then dismissing a tour from the Help menu.
