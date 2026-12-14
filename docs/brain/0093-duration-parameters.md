# 0093. Duration parameters with selectable units, range limits and custom picker

- Status: Implemented
- Date: 2026-12-14

## What
The generated editor uses `DurationInput`, `DurationPicker` and `DurationUnit` for `TimeSpan` and `TimeSpan?`.
A slider, editable amount, unit picker and popover stopwatch picker (with hours/minutes/seconds/millis steppers and range-filtered quick presets) share one duration. `ParameterSpec` exports inclusive
`x-duration-min` and `x-duration-max` strings derived from `[Range(typeof(TimeSpan), ...)]`.
The editor enforces the bounds and the server still validates the original attribute.

## Why
A duration can span milliseconds to hours. The selected unit controls the default slider span and
the meaning of a bare number. Explicit units and compound input still work. Numeric JSON Schema
bounds would not apply to a duration stored as a string.

## Consequences
Changing the display unit leaves the exact tick count and preset unchanged. Without an attribute the
track starts at zero and extends to 1000 ms, 60 s, 60 min or 24 h, expanding for larger typed values.
The plan's overall run duration uses its own scale (0073).
