# 0098. Trace span preview and pinned details

- Status: Implemented
- Date: 2026-12-17

## What
The waterfall keeps the delayed hover preview from 0086. Clicking a row, tapping it
or using Enter or Space opens a native popover with a scrollable inspector.
Desktop places it on the right and phones show it as a bottom sheet.

## Why
A hover preview disappears when the pointer moves. Pinning the details makes long
attribute values readable and selectable. Native popovers handle Escape and outside
clicks while keeping the rest of the waterfall interactive.

## Consequences
The timing bar splits one span into self time and time covered by its direct
children. The separate self share uses the bee or call duration from the API.
SpanInspector surfaces common request, database and error fields and keeps
all recorded attributes accessible. Speed and service colours follow 0089.
