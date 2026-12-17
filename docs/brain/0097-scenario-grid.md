# 0097. Shared scenario grid

- Status: Accepted
- Date: 2026-12-17

## What
The plan editor and run overview share the centered 96 rem content area and the
`.scenario-grid` rule in `app.css`. This replaces the separate results width in 0095.

## Why
At the same available width, users can follow scenario entries from the plan to
the run without having to locate them in a different row.

## Consequences
Both views fit up to four columns with a preferred minimum of 17 rem and a gap
of 0.65 rem. At viewport widths up to 640 px both use one column.

## Returning from a scenario
The scenario switcher in the breadcrumb identifies the current scenario. On a
scenario page, RunNavigation replaces the Overview chart icon with a back arrow
and leaves the link unselected. This keeps the run tabs in the same order and
gives direct links to scenarios a predictable way back to the run overview.
