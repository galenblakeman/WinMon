# History gauges

Selected on 2026-12-23: three gauge styles that show each resource's recent history as a mini chart.

## Why

The other [gauge styles](GAUGE-STYLES.md) show the current level and one peak mark. They cannot show whether a peak was a short spike or a long load. The main chart does, but Compact view and a collapsed chart panel hide it.

## Choices

| Style | Drawing | Peak mark |
| --- | --- | --- |
| History line | A line over a light fill, with a dot at the current reading | Short vertical line |
| History bars | The highest reading in each interval, with the newest bar at full strength | Cap on the highest bar |
| History backdrop | The line chart fills the tile behind larger text | Short vertical line |

## Decisions

- **Same window as the peak.** The charts span the existing gauge peak window, so the peak mark is always on the chart and there is no second time setting.
- **Same scales.** Percentages use 0–100% and network uses its automatic scale, as on the other gauges.
- **Same height.** The styles fit the shared 98 DIPs.
- **Gaps stay empty.** Sampling gaps, missing readings and readings from another disk or adapter break the chart.
- **Whole details only.** In the line and bars styles the detail shares the value's row. When all of it does not fit, it is left to the tile's tooltip rather than cut to part of a reading.
- **Fixed bar intervals.** Bars follow the clock rather than the current moment, so a sample never moves between bars. An extra bar holds the oldest part of the window while the newest fills: 25 bars, or 13 below 92 DIPs.
- **Backdrop legibility.** The value uses the text color instead of the resource color, and the line is drawn at half strength because it can pass behind the text.

## Landed

- `GaugeStyle` gained the three values. Bowl is still the default.
- `MainWindow.Gauges.cs` supplies the history, `MetricGauge` draws it and `MetricReadout` lays out the tiles, in both Full and Compact views. Settings and the guided tour offer the styles, and the Settings preview charts a sample spike.
- Peak labels appear beside the resource name as on arc gauges.
- The `gauges` and `compact` smoke modes render every style.

## Departures

- The mockup kept an empty scale for an unavailable reading. The gauge is hidden instead, like every other style.
- The mockup had 24 bars and no peak mark on the backdrop. The extra bar keeps the whole window covered, and the backdrop has the mark so the peak setting's explanation is true for every style.
