# Third-party licenses in About

## Decision

Keep the About dialog focused on WinMon's identity, update status and actions. A separate scrollable dialog lists dependency names, resolved versions, licenses and links to their terms. The optional sensor components appear first; Microsoft packages remain accessible in a collapsed section so they do not dominate the view. This follows the mockup's two-window layout without adding a dense package table to About.

The desktop list covers runtime packages in the ordinary `net10.0-windows` restore graph. The Store variant omits the TraceEvent branch and optional sensor service; it keeps `System.Management`. The optional sensor list uses the sensor service's Windows package graph, the embedded PawnIO.Modules version and the bundled PawnIO installer version recorded in its notices. Platform-specific non-Windows `System.IO.Ports` packages are omitted. A dependency change requires reviewing the list against the resolved graphs and bundled sensor notices.

## Implementation

`AboutWindow` opens `ThirdPartyLicensesWindow` as an owned dialog. The new view uses a static, reviewed package list; it does not scan the developer's NuGet cache at runtime. Links open in the default browser and failures are logged. The license identifiers and package names remain unchanged across languages; all interface labels are translated.

## Landed result

The About link, separate license dialog, Store-specific list and ten-language interface text landed in `src/WinMon/Controls/` and `src/WinMon/Resources/`. The dialog lists more packages than the three examples in the mockup; it keeps the same compact row pattern and excludes a Download column. Microsoft packages are collapsed by default. The optional sensor notices and license files remain in `src/WinMon.SensorService/`.
