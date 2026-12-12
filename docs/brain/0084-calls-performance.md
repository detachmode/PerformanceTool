# 0084. Reusing Calls analysis

- Status: Accepted
- Date: 2026-12-12

## What
Keep one overview and one detail response for a finished run in the API client.
Use the full URL as the key, including the run ID, filters and page size. Running
and paused runs bypass this cache. Clear both entries on a run switch and before
each final refresh after a stop.

## Why
Returning from Logs used to repeat both requests. In simulation the browser
also rebuilt the entire set of retained calls on every endpoint selection.

## Consequences
The simulation prepares an endpoint index after the first render of a completed
run. A direct visit to Calls can still build it on demand. The index keeps
grouped facts for retained calls until the store changes or is released.
Completion, eviction and detail replacement invalidate it. Group names are
resolved across the run before scenario filters are applied, preserving the
adaptive path grouping used by the server.
