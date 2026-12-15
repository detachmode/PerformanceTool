# 0095. Plan grid width and editor scrolling

- Status: Implemented
- Date: 2026-12-15

## What
The plan editor centers up to 96 rem of content in the space left by navigation and open panels.
The same grid rule fits up to four cards across, with a preferred minimum of 17 rem per card.
The settings panel, Try column and duration picker contain their own vertical scrolling.

## Why
A fixed three-column grid used to switch to automatic sizing when opening settings. That could
increase the column count as the available width shrank. The shared rule allows more room on wide
screens and keeps cards clear of the desktop panel. Scrolling past the last parameter should leave
the underlying plan in place.

## Consequences
The grid can lose columns as the panel opens. This updates the space reservation described in 0068.
The run results grid keeps its existing width. The duration picker can shift vertically near either
viewport edge, with internal scrolling on short screens.
