# 0086. Inspecting downstream calls

- Status: Implemented
- Date: 2026-12-12

## What
Keep the trace hierarchy in 0063. Every outbound request sends its own call span as parent within the bee trace. The Calls inspector links to that branch by span ID. The bee opens the full trace. Both projections use the same tree-ordered view from 0065, bounded to 500 spans. Service lanes separate overlapping spans. Height shows self time relative to the largest visible self time.

## Why
A single trace preserves ordering, sampling and the relationship between steps. A call branch lets the user isolate downstream work. If the branch root is missing, show a warning and the available tree.

## Consequences
The trace index lists stored successes. The tracing example registers its local Jaeger on port 16687 for on-demand reads of missing traces using the recorded bee ID. These reads require lookup=true, do not persist spans and depend on Jaeger retention. Other hosts continue to use their stored traces by default.

Compare links to run-scoped Calls while a run is running or paused. This avoids replacing shared live state. Shortcuts that require the loaded snapshot stay hidden in that mode.

## Stored trace browser
Recent run summaries count successful fetches with positive span counts. The explorer can therefore open the most recent run with saved traces without requesting a separate index for every run. Only the chosen run's index is loaded. Filter by bee number, trace ID or selection reason. Refresh reloads the counts and index after background collection. Choosing a saved trace reads storage only. Opening a bee explicitly can use the on-demand lookup when there is no saved entry.

## Waterfall interactions (v0.3.4)
The 3D trace view was removed; the waterfall is the only view. Spans take their colour from speed (fast green, slow amber, failed red; `TraceTree.ClassifySpeed`), and ancestors of a slow or failed span carry an amber or red border, dot or `+N` pill (`DescendantWorstSpeed`). Rows collapse and expand (all, subtree, single), and the focus-branch icon pushes onto a stack that `← Back` pops. The hover popup is a speech bubble that opens only after the pointer rests for 550 ms, never overlaps the row (above or below), and hides again when the pointer moves. The copy button puts the popup data plus `TraceId`, `ParentSpanId` and inherited `beesharp.*` attributes on the clipboard. The bee box reuses the top bar's "Go to bee #" pill with a live lookup.
