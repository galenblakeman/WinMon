# Desktop menus

The Full window uses the existing title row for File, View, Tools and Help. File groups incident opening, CSV export, Settings and Exit. View groups Compact view, Keep on top and History. History also has a direct button at the upper right of the chart. Tools opens Hardware Info, CPU/GPU stress test and Network Speed Test. Help opens the Guide and the standalone About WinMon dialog. Compact retains Full and Keep on top in the title bar. F1 opens the Guide in either view. Hardware Info reads the inventory on open or refresh. About displays product details, updates and the logs link.

The title bar uses WPF Menu and MenuItem controls for native menu interaction and localized access keys. The header template reserves the regular title-bar height and the menu popups use the existing theme brushes. Guide actions can open a menu and point to its command. File → Open incident reuses the History window and its incident chooser.

The Tools menu opens the [standalone stress test](STRESS-TEST.md).

## What landed

The menu layout and direct History action landed as designed. The standalone stress test handles the workload in a separate process.
