# Shared Activity search

The first row of the expanded Activity pane places the tabs on the left and Search on the right, beside the collapse button. On the next row, the active tab groups Top, sorting, and filters on the left and displays its stats on the right. At narrower widths the controls can wrap as a group or into separate items, depending on the tab.

One search query carries across Processes, Services, Connections, and Usage. Each view applies its existing matching rules and the window keeps the query in memory. Top and other list preferences belong to each tab. Ctrl+F expands the pane and selects the query. Escape clears a focused nonempty query before it can leave a historical selection. Cross-tab navigation updates the shared query when it needs to clear a filter or show a specific PID.

## Landed

`MainWindow` hosts the search field and coordinates the query. Each activity view owns the layout of its toolbar and stats. The shared field is visible in the collapsed header and focusing it reopens the pane. The final layout uses the original WinMon toolbar styles with an estimated 260-DIP search width from the mockups. Narrow Connections views can trim the traffic summary to leave room for the controls. The full summary remains available in its tooltip and accessible name.

Ctrl+Tab and Ctrl+Shift+Tab reveal Activity and cycle its tabs in visual order. The shared query and the caret in a focused Search field carry across the switch.
