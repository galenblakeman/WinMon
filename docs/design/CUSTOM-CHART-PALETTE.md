# Custom chart palette

Designed on 2026-11-28.

## Scope

Settings → Appearance has **Theme & Charts**, **Gauges**, and **Custom Palette** tabs. Theme & Charts holds the theme, chart options, temperature units and an expanded chart-only preview. Gauges holds the gauge style, peak window and a gauge-only preview. Custom Palette starts with **Copy from palette…** and shows the color fields below it. The editor and every palette option show all seven colors in the same order: CPU, Memory, Disk #1, Disk #2, Network, GPU, and Temperature. WinMon adjusts each color for the active appearance. Named palettes, separate light and dark values, and import and export are deferred.

## Editing and preview

- On the first visit to **Custom Palette**, seed the fields from the selected built-in palette’s base colors for the current appearance. The first valid edit or preset copy makes **Custom** available in Theme & Charts, where the user can select it independently. A visit alone keeps the active palette and saved preferences as they were.
- Give each row a visible label, a swatch button that opens a color picker, and an editable `#RRGGBB` field. Keep all seven rows available regardless of which devices or sensors are connected. Accept upper- and lowercase hex digits and normalize to uppercase on commit. Each field and swatch button has a resource-specific accessible name. The editor and picker support keyboard navigation, and closing the picker returns focus to its swatch.
- Add **Copy from palette…** to replace the draft with a built-in palette. Allow the user to undo that replacement until they save. Editing one color leaves the other six intact.
- Update the existing Appearance preview with the last valid draft. If a field is incomplete or invalid, keep its previous valid preview color, show an error on focus loss or Save, and keep Settings open until the entry is fixed or discarded. Indicate when the displayed color differs from the entered color and show the effective chart and readout values where they differ.
- Show an expanded overview chart on Theme & Charts and the six gauge samples on Gauges. **Preview CPU Focus** shows a sample temperature trace, legend and right-hand axis for the selected palette in the selected temperature unit. The preview uses local resources and leaves the running dashboard alone until Save.
- Preserve drafts while switching tabs, navigating Settings or trying other palette selections. **Save** persists the selected palette and any valid custom edits together, even when a built-in palette is active. An invalid color sends the user to the Custom Palette tab and focuses the first invalid field. **Cancel** discards the whole Settings draft. Switching back to Custom restores its saved colors. **Reset chart preferences** continues to reset chart options and leaves the saved custom palette available.

## Rendering and persistence

- Keep the existing `ChartPalette` preference as the selection and add an optional custom palette value in `MonitorPreferences`. Use `Custom` as the stable selection identifier and named fields for the seven opaque sRGB colors. Expose Custom in the selector once a saved or draft definition exists. `PreferenceStore` should accept existing files as before. A missing or malformed custom definition is treated as absent, and a selection of Custom without a valid definition falls back to Classic.
- Resolve the picker’s seed values, Settings swatches, Appearance preview, and main window through the same `ChartPalettes` logic. Store original values and resolve brushes when the palette or appearance changes. Reuse the contrast targets in the current code: 3.5:1 for chart strokes against the plot, 4.75:1 for gauge readouts against the panel alongside the existing plot check, and 4.75:1 for the temperature stroke and legend against the plot. Publish the custom temperature brush through `TemperatureOverlayAccent` for CPU, Disk, Second disk, and GPU Focus wherever those charts show temperature. The axis keeps its existing styling.
- Treat Custom as an explicit choice when the appearance changes, including when a System appearance switches between light and dark. Recalculate the displayed colors for the new surfaces. Keep the existing built-in pairing rules, line styles, and Colorblind palette behavior. Windows high contrast uses system brushes for the preview and dashboard while the saved custom values remain available.
- Limit custom colors to the monitoring roles that already consume palette brushes. Use the appearance’s accent for interface controls and the Classic accent for the dark fallback that currently derives from CPU. Apply the same rule in the preview and dashboard so changing CPU does not recolor buttons, pins, or other interface accents that use that fallback.
- Use XAML for the editor layout. Add new UI text, error messages, and accessible names to all ten `Strings` resource files and regenerate their typed properties.

## Acceptance checks

- Create from a built-in palette, edit with the picker and keyboard, recover from invalid hex, undo a palette copy, and verify focus returns to the initiating control. Check the editor at minimum Settings width with long translations.
- Verify Save, Cancel, selecting a built-in palette after editing, switching back to Custom, chart reset, restart, and fallback from missing or malformed custom values. Confirm existing preferences still load.
- Compare chart and readout brushes in the preview and dashboard across light, dark and translucent finishes. Check adjusted values and Windows high contrast. Verify the temperature color in the Focus preview and in CPU, either disk, and GPU Focus views with fixture data.
- Extend `gauges` smoke coverage for the editor and preview and use `snapshot` for Focus output. Inspect the captures and run full Desktop and Store verification when implementing.

## Landed

Theme & Charts places the chart palette label beside its selector and the reset button below the expanded chart preview. The CPU Focus preview checkbox is available for every palette and stays checked when switching palettes. Gauges reuses the preview control and shows only the gauges. Custom Palette opens directly to the preset copy action and editor. Settings saves the custom palette with the other appearance preferences. The editor uses the Windows color dialog and also accepts hex input directly. The preview and dashboard share the resource and temperature color resolution.
