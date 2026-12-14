# 0091. Scenario descriptions and editor parameter groups

- Status: Implemented
- Date: 2026-12-14

## What
The Try column groups generated fields by the existing `[Advanced]` attribute and nested types.
An optional `x-advanced` JSON Schema flag carries that distinction from the server to the client.
Scripts use `.WithDescription(...)` and compiled scenarios override `Description`. Both accept basic
Markdown rendered by the same `MarkdownBlock` as assistant replies.

## Why
Compact spacing keeps each hint near its input. A divider separates advanced fields and a left rule
marks nested groups without a shaded edge against the last line of help.
The description is visible while configuring a test. It collapses for Try results and opens on demand
from the scenario page so it leaves room for run data.

## Consequences
The picker uses a plain first line so links cannot interfere with selection. The run inspector and
scenario page use the current catalog definition, like the scenario type name. Editing or removing a
definition can change the description shown for a past run. No preset or run storage changes are needed.
