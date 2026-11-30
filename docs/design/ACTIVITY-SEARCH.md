# Shared Activity search

The Activity header places the tabs on the left and the shared Top dropdown and Search field on the right, beside the collapse button. On the next row, the active tab groups sorting and filters on the left and displays its stats on the right.

One search query carries across Processes, Services, Connections, and Usage. Each view applies its existing matching rules and the window keeps the query in memory. The window also saves one Top limit for all four tabs. Each tab keeps its own sort and filters. Ctrl+F expands the pane and selects the query. Escape clears a focused nonempty query before it can leave a historical selection. Cross-tab navigation updates the shared query when it needs to clear a filter or show a specific PID.

## Landed

`MainWindow` hosts both shared controls. Each activity view owns the layout of its toolbar and stats. Top and Search stay visible in the collapsed header and focusing either reopens the pane. Search can shrink from 260 DIPs at narrower widths. Narrow Connections views can trim the traffic summary to leave room for the controls. The full summary remains available in its tooltip and accessible name.

Ctrl+Tab and Ctrl+Shift+Tab reveal Activity and cycle its tabs in visual order. The shared query and the caret in a focused Search field carry across the switch.
