# Background picture

Requested on 2026-12-23: a picture behind WinMon with an opacity setting, across the whole window or only the chart.

## Goal

Let a user personalise the window with one picture while text and chart lines stay readable in every theme, whatever the picture contains.

## Design

Three scopes were mocked up: chart only, the whole window at one opacity, and the whole window with the chart leading. The third was chosen. One picture fills the window below the title bar. The chart shows it at the chosen opacity, from 5% to 40%, and gauges and lists show it at up to a third of that.

- **Text contrast.** `BackgroundPicture.PanelOpacity` lowers the panel share until the theme's muted text clears 4.5:1 over the worst picture possible: pure white under a dark theme, pure black under a light one. Copper, Frost and Porcelain therefore show less of it at the highest setting.
- **Chart lines.** Traces are thin, so at 35% a white picture cut the purple Network line to about 1.1:1. While a picture is shown, each trace gets a plot-colored outline and each label inside the plot gets a backing. Outlines are drawn under every trace, so one resource cannot hide another.
- **Heatmaps** keep a plain plot, because their shades are the data.
- **Solid surfaces.** The title bar, menus, dialogs, search box and dropdowns keep the theme. The translucent brushes live in the resources of the full and compact views, not the application.
- **Process rows** normally paint the window surface, so they turn transparent while a picture is shown.
- **Finishes.** The picture replaces the system backdrop of glass finishes and the panel grain of Copper and Gunmetal. Windows high contrast hides it.
- **Storage.** WinMon keeps its own copy beside the settings file, scaled to at most 2,560 pixels and turned by the photo's recorded orientation. Moving the original does not matter. Replacing or removing the picture deletes the copy after the settings are saved. Settings accept only file names WinMon creates.

## Landed

- **Appearance → Theme and charts** has Choose, Remove and an opacity slider. The preview shows the draft until Save.
- `CpuGraph.Picture` draws the part of the picture behind the plot and follows splitters and resizing.
- The `gauges` smoke renders a hard black-and-white picture in Dark, Light, Copper and Slate, plus compact view and Settings. It fails if process rows hide the picture. Tests cover storage, rollback, orientation, contrast in every theme, chart blending and Settings.

## Departures

- The mockup's **Show behind** choice was dropped once the whole window was selected.
- The contrast guarantee covers muted text on panels. Colored gauge readouts are not rechecked against the picture.
- Transparent areas of a picture are not preserved, because the copy is a JPEG.
- Pop-out monitors, dialogs and longer-trend charts keep the plain theme.
