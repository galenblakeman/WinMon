# Desktop menus and CPU stress test

The Full window uses the existing title row for File, View, Tools and Help. File groups incident opening, CSV export, Settings and Exit. View groups Compact view, Keep on top and History. History also has a direct title-bar button. Tools opens Hardware Info and Stress Test. Help opens the Guide and the existing About tab. Compact retains Full and Keep on top in the title bar. F1 opens the Guide in either view.

The title bar uses WPF Menu and MenuItem controls for native menu interaction and localized access keys. The header template reserves the regular title-bar height and the menu popups use the existing theme brushes. Guide actions can open a menu and point to its command. File → Open incident reuses the History window and its incident chooser.

The modeless Stress Test window lets the user select one to the number of available logical processors and a duration from 10 seconds to five minutes. Start creates dedicated CPU workers with a shared monotonic deadline. Stop, closing the tool and application shutdown cancel the workload. The UI thread and the monitoring loop stay independent of the CPU workers.

The implementation includes a single CPU workload with a configurable worker count. The feature smoke opens the Tools submenu, renders the test setup and exercises Start and Stop. The Compact smoke checks the menu-to-Compact round trip and the return of the Full window's menu.
