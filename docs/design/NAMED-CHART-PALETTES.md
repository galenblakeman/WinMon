# Named chart palettes

Proposed on 2026-12-01. This extends the [custom chart palette](CUSTOM-CHART-PALETTE.md) editor.

## Preferences layout

Use the existing **Custom palette** tab under **Preferences → Appearance** and pluralize its label to **Custom palettes**. Show the palette library in that tab and open the same seven-color editor in an owned dialog for both New and Edit. The list keeps names, swatches, and actions visible together. Let the toolbar wrap and keep the palette name column flexible at the 640-DIP minimum Preferences width.

```text
Theme & Charts   Gauges   Custom Palettes

[ New palette… ]  [ Import… ]  [ Export all… ]

Name      Colors
Midnight  ■ ■ ■ ■ ■ ■ ■  In use          [ Edit… ] [ ⋯ ]
Glacier   ■ ■ ■ ■ ■ ■ ■                  [ Edit… ] [ ⋯ ]
Ember     ■ ■ ■ ■ ■ ■ ■                  [ Edit… ] [ ⋯ ]

                                       [ Cancel ]  [ Save ]
```

- **Theme & Charts → Chart palette** continues to choose the palette used by the charts. Show built-ins first and named custom palettes below them, with the existing seven swatches. Choosing a palette there also drives the existing chart and gauge previews.
- The list shows the name and seven swatches for each palette. **In use** identifies the palette currently applied to the dashboard. After a pending selection change, use **Selected for charts** to mark the choice that will apply on Save. The row menu contains **Use for charts**, **Duplicate…**, **Export palette…**, and **Delete…**.
- **New palette…** opens the editor with an empty Name field and colors seeded from the pending chart palette. **Edit…** opens the same dialog with the row’s current name and colors. The dialog contains the Name field, **Copy colors from…**, and the seven labeled swatches and hex fields, followed by **Cancel** and **Done**. **Copy colors from…** accepts built-ins and custom palettes and offers the existing undo action after a copy. In an empty library, show New and Import as the two available actions.
- **Duplicate…** opens the New palette dialog with copied colors and a unique suggested name. Confirm deletion by name and offer Cancel as the default. If the palette is the pending chart selection, the confirmation explains that saving will switch charts to Classic. After deletion, focus the next remaining row, or New if the library is empty.
- Use ordinary keyboard-operable controls and visible text for chart selection and errors. Give each row menu an accessible name that includes the palette name. Focus Name when the editor opens. Return focus to the initiating control on Cancel, and to the updated row on Done.

## Drafts and saving

**Done** validates the dialog and adds or updates one entry in the Preferences draft. Use each field’s last valid value for swatches while the text is invalid. Focus the first invalid name or color field on Done. Dialog **Cancel** discards changes from that opening. Names are trimmed, contain 1–64 characters, exclude control characters, and are unique among custom palettes using a case-insensitive ordinal comparison. Mark custom choices as a group in Theme & Charts so localized built-in labels can coexist with imported names.

Save commits the library and the chart selection together through the existing Preferences save path. Cancel discards edits, additions, deletions and imports made in that session. **Reset chart preferences** preserves the custom palette library. Changing appearance recalculates effective colors for the seven monitoring roles through the existing contrast and high-contrast paths.

## Import and export

- **Export palette…** writes the palette from the row menu. **Export all…** writes the entire draft library. Both include edits accepted with Done, even before Preferences Save. The file is written when the user completes the file dialog and remains on disk if they later cancel Preferences. Show this behavior in the dialog’s accompanying text or export status.
- **Import…** opens one palette file. Validate the whole file before changing the draft. Show the number of palettes and the resulting names before confirmation. Import adds copies and focuses the first imported row. Keep the pending chart selection as it was until the user explicitly chooses a different palette.
- Resolve duplicate names against the draft library and earlier items in the file, in file order. For example, importing another `Midnight` when `Midnight` and `Midnight (2)` already exist yields `Midnight (3)`. Trim the base as needed to fit the suffix within the name limit. The confirmation shows any renamed entries. Existing palettes keep their colors and identity.
- Reject malformed JSON, unsupported format versions, empty palette lists, missing or invalid colors, and files above the proposed 1 MiB limit. Show the file name and the failing palette or field when available. Read and validate before applying any additions. Report I/O failures in Preferences.
- Offer export-all when the library contains a palette. Check the serialized size against the same 1 MiB limit before export. If the bundle exceeds it, direct the user to export individual palettes. Write through a temporary file next to the destination and replace the destination only after a successful write and any overwrite confirmation.

Both export commands use the same UTF-8 JSON format with the proposed `.winmon-palettes.json` extension. Write the original opaque sRGB values in uppercase `#RRGGBB`. Version 1 contains palette names and seven role colors. Local IDs, the active selection, appearance and other settings stay in Preferences.

```json
{
  "format": "winmon.chart-palettes",
  "version": 1,
  "palettes": [
    {
      "name": "Midnight",
      "colors": {
        "cpu": "#75BFFF",
        "memory": "#B794F6",
        "disk": "#70D6A3",
        "secondDisk": "#FFD166",
        "network": "#56D8E7",
        "gpu": "#E89AC7",
        "temperature": "#F97B72"
      }
    }
  ]
}
```

## Persistence and upgrade

Store a collection of entries with a stable GUID, display name and the existing `CustomChartPalette` value. Keep `ChartPalette` as the selection preference. Preserve built-in identifiers, and represent a named selection as `custom:<guid>`. At the rendering boundary, look up the selected entry once and pass its colors through the existing `Custom` rendering path. This keeps UI accents, built-in pairing, line styles and temperature brush behavior consistent across previews and the dashboard.

When loading older preferences without the new collection, convert a valid legacy `CustomPalette` to one entry named `Custom` using a fixed migration ID. Map a legacy `ChartPalette` of `Custom` to that ID. Preserve a selected built-in even when a legacy custom palette was saved alongside it. Save the new representation through the normal Preferences save path. An explicitly empty new collection is authoritative, including after deleting the final migrated palette. Skip malformed saved entries individually and use Classic if the selected custom ID fails to resolve. Give imported and duplicated entries fresh IDs so future edits and renames affect only their intended entry.

## Implementation acceptance

- Verify legacy migration with a custom or built-in selection, deleted-last-palette behavior, rename and restart, selection fallback, and how dialog Done and Cancel interact with Preferences Save and Cancel. Check that deleting or renaming one palette preserves the identity and colors of the others.
- Round-trip selected and all exports through a clean profile. Verify draft exports, name collisions, invalid files, unsupported versions, cancellation, and read/write failures. Confirm rejected imports leave all draft entries untouched.
- Check keyboard and screen-reader operation, focus after dialogs, and wrapping at minimum width with long translations. Localize new labels, status, and errors in all ten resource sets. Extend `gauges` smoke coverage for the library and preview, and `snapshot` for an imported temperature trace. Run full Desktop and Store verification and inspect smoke captures.

## Delivery status

The existing tab hosts the library. New and Edit share an owned editor dialog, and Done stages entries until Preferences Save. The library groups named entries below built-ins in the chart selector. Import validates and stages a complete file, and export writes one or all entries using the same format. The empty library presents New and Import with Export all disabled.
