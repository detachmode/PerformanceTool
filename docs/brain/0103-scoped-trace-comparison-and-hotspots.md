# 0103. Scoped trace comparison, hotspots and trace selection

- Status: Accepted
- Date: 2026-12-18

## What
Scope trace span comparisons (`TracePercentiles`), hotspot aggregation (`TraceAnalytics.BuildHotspots`)
and trace fetching (`TraceSelector`) by scenario entry, step and enclosing call context instead of
matching across the whole run by endpoint or raw span name alone.

- **`TracePercentiles.Build`** (`src/Beesharp.Contracts/TracePercentiles.cs`): accepts a `scope`
  (`step` [default], `scenario`, `run`), resolves every span's owning `CallFact` (`Entry`, `Step`,
  canonical endpoint) by walking `ParentSpanId`, and for downstream spans also matches the relative
  ancestor operation path from the owning call down to the span.
- **Traces Compare UI** (`src/Beesharp.Client/Traces/SpanBenchmarks.razor`, `SpanComparison.cs`):
  loads `step`-scoped percentiles by default, displays the active scope, and provides an explicit
  scope toggle (**This step** / **This scenario** / **Whole run**). `SpanComparison.Align` also
  includes destination when aligning sibling spans.
- **Hotspots** (`src/Beesharp.Contracts/TraceAnalytics.cs`, `TraceContracts.cs`, `Beesharp.Cli`):
  adds `--entry`, `--scenario`, `--step` and `--by-step` to `beesharp runs hotspots` and
  `GET /api/runs/{runId}/hotspots`. When an endpoint is called from multiple `(Entry, Step)`
  contexts (or `--by-step` is set), hotspots group per `(Entry, Step, Endpoint)` so slow calls are
  only baselined against typical calls from the same scenario and step. Downstream hotspot keys use
  normalized operation and destination (`Service`, `Kind`, `Operation`, `Destination`) instead of raw
  span name.
- **Trace selection** (`src/Beesharp.TraceStore/TraceSelector.cs`): buckets slow and typical calls by
  `(Entry, Step, Endpoint)` under the existing `MaxTraces` (500) and `MaxEndpoints` (200) caps,
  reusing already-selected typical bee traces when they also cover another step of the same scenario.

## Why
Different scenarios and steps frequently call the same HTTP endpoint or trigger the same downstream
span (e.g. a shared service or database query) under different payloads, state or call chains.
Pooling them run-wide caused three related problems:

1. The Traces Compare panel compared a span against traces from a different scenario, step or parent
   call, producing misleading deltas and unmatched rows.
2. `beesharp runs hotspots` baselined slow calls from one scenario/step against typical calls from
   another, and merged generic span names like `POST` or `SELECT` across different targets.
3. `TraceSelector` tracked slow/typical traces per endpoint only, so one scenario could claim the
   slowest slots while another claimed the typical slots, leaving no same-scenario baseline trace.

## Consequences
- `GET /api/runs/{runId}/traces/{traceId}/spans/{spanId}/percentiles` always loads the run's call
  facts (even for downstream spans) so any span can be anchored to its owning `(Entry, Step, Endpoint)`
  even when Beesharp's own spans were not exported to the trace store.
- Narrowing Compare to `step` by default may yield fewer or no saved examples if a trace was not
  fetched for that step; the UI shows the scope clearly and lets the user widen to `scenario` or
  `run` with one click rather than silently mixing unrelated traces.
- Total fetched traces remain bounded by `TraceFetchOptions.MaxTraces` (default 500) and round-robin
  selection, with typical trace reuse across steps of the same bee preventing trace count inflation.
