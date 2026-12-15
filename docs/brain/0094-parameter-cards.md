# 0094. Parameter groups and plan cards

- Status: Implemented
- Date: 2026-12-15

## What
Both editors stack controls inside nested objects and named sections. Inline Markdown descriptions
preview five lines with Show more when the text overflows. This updates the inline disclosure in
0091, including during Try results. The scenario page keeps its popup.

Plan cards show every visible field under its group heading. Apply `[HideOnCard]` to a property
or nested object to count its leaf fields in “N more values”. For a flat section declared with
`Display(GroupName = ...)`, mark each property to hide. See [Catalog browse](../../examples/catalog-browse.cs).

## Why
Two duration sliders compete for space when a group just fits two columns. A single column keeps
their amounts, units and pickers aligned. Counting hidden values lets authors keep cards compact
without moving frequently edited settings into More options.

## Consequences
The optional `x-hide-on-card` schema flag travels with the definition. Presets are unchanged.
Advanced fields also count toward the total. Full inspection includes hidden fields, so use
`[Secret]` for credentials. Lists and dictionaries retain their item and key counts.

## Duration controls
The picker and cards share `DurationUnit.Display` for values like `1 min 1 sec`. Set duration
replaces the draft. Add time increments it by a millisecond, second, minute or hour, preserving
the other components. A button is disabled if the full increment would exceed the declared maximum.
Apply commits the draft. The preset format and compact duration parser stay unchanged.

## Spawning controls
The desktop settings panel leaves more space above Identity & Spawning and Scenario Parameters.
A compact neutral panel keeps pattern, rate and the optional scenario in-flight limit together. The badge shows
the effective rate for both patterns (0034). Slow above stays separate because it classifies calls.
