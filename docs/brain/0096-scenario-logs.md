# 0096. Scenario logs outside steps

- Status: Implemented
- Date: 2026-12-15

## What
A log emitted outside a step carries step -1. Startup and teardown messages have the
scenario entry's index, sequence -1 and a phase prefix. Both storage providers keep
these messages once per entry. A bee's Logs tab loads them in a separate, collapsible
section. The Steps tab groups the bee's own unassigned messages under Outside steps.

## Why
Startup and teardown run once per entry. Duplicating those lines for every execution
would inflate counts and obscure which bee emitted a message. Using step zero for
unassigned logs could hide them when a bee skipped the first declared step.

## Consequences
Shared lines are excluded from bee outcome filters, bee log counts and bee log copies.
The Logs page always shows every level, including zero counts, to keep scenario buttons
in place during filtering. Existing stored runs retain their original step assignments
and cannot recover messages that were never saved.
