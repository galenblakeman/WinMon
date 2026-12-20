# Narrow dashboard

The dashboard can shrink to 600 DIPs with or without Ask AI. The sidebar adds at least 280 DIPs, for a combined minimum of 880 DIPs.

Below 900 DIPs of usable dashboard width, Search becomes a magnifier button in the activity header. The button and Ctrl+F reveal the shared search field on a second row and focus it. Leaving the field closes the row. The icon is accented while a query is active. Escape clears the query first and dismisses the empty row on a second press. Resizing keeps the query and the selected activity tab.

The Processes toolbar hides the system-wide process, thread, and handle totals below the same threshold. Per-process columns stay available. Below 720 DIPs the History column shrinks from 160 to 64 DIPs and CPU, GPU, Memory, and I/O use narrower columns to leave room for process names.

The full-view arc meters keep their live values and peak ticks in one row. Their header peak values and icons hide below 900 DIPs and the meter tooltip still reports the peak. The Ask AI dock retains its existing gauge sizing behavior.

The implementation uses the activity header's measured width. The smallest-window layout additionally shortens the process sparklines to accommodate the 600-DIP minimum.
