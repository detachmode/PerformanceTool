# 0099. Comparing a span with endpoint percentiles

- Status: Implemented
- Date: 2026-12-17

## What
The pinned inspector offers P50, P95 and P99 within one run. Choosing an example
opens the matching branch and compares its span durations with the original.
The Original button returns to the original bee, branch and selected span.

## Why
Trace selection favours slow and failed calls. For recorded calls, the server
matches trace and span IDs to call facts, uses the Calls page's canonical endpoint
and calculates nearest ranks across the run. Only successful calls contribute
unless every call failed. For downstream operations we only have saved spans.
The UI labels that sample and groups it by service, kind and HTTP method plus
route and destination. In the absence of a route template, use a normalized
request path without query data before falling back to the span name. A bare
POST would otherwise mix payments and refunds. The same success rule applies.

## Consequences
The run endpoint `GET /api/runs/{runId}/traces/{traceId}/spans/{spanId}/percentiles`
reads stored data on demand. A saved example must be visible in the bounded
waterfall. The closest duration wins, with bee sequence and span ID breaking ties.
The inspector shows the target and approximate example separately. An unsaved
trace has no distribution. The server reads the run's stored spans and, for a
direct call, the run's call facts. Large runs can take longer to inspect.

The comparison aligns children by parent, service, kind, name and visit order.
Unmatched rows get a dash. The table shows inclusive span durations, so nested
differences overlap. Opening a duration navigates to that branch. The URL keeps
the focused branch while the comparison itself lives in the current inspector.

## Inspector layout
This supersedes the pinned popover in 0098 and the waterfall folding controls.
The traces page uses the full viewport width and height like `/calls` and `/logs`:
a collapsible full-height left rail holds the run picker, status chips (All, Failed,
Slow) and saved trace list, while the right pane hosts the trace toolbar, waterfall
and span details. Opening details used to change the time scale and cover saved rows.
The waterfall keeps its width and scrolls independently, expanding to full height
when nothing is pinned and splitting cleanly above the selected span when pinned,
with summary/attributes on the left and comparison/IDs on the right on wide screens.
The longest direct child gives context for the duration. Child spans may overlap,
so self time comes from the trace engine. Attributes and IDs are always inline.
Focus branch and Back provide explicit navigation through large trees.
