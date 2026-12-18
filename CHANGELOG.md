# Changelog

All notable changes to Beesharp are documented here.

## v0.3.15 — 2026-12-18

### Scoped trace comparison, hotspots, Aspire trace store and Traces UX

- Scoped trace span comparison (`TracePercentiles`) to the same scenario, step, enclosing call and call-tree path by default, with a **This step / This scenario / Whole run** toggle in the Traces Compare inspector.
- Added `--entry`, `--scenario`, `--step`, and `--by-step` to `beesharp runs hotspots` and `/api/runs/{runId}/hotspots`, automatically separating endpoints shared across scenarios/steps and normalizing downstream hotspot keys by operation and destination.
- Updated `TraceSelector` to bucket slowest/typical traces by `(scenario, step, endpoint)` under the existing trace caps while reusing typical multi-step bee traces across steps.
- Added a **Scenario filter dropdown** and drag-to-resize sidebar handle to `/traces`, and turned **Copy link** into an icon-only share button with a **Copy link to clipboard** menu.
- Added `AspireTraceStore` (`TraceStore.Kind = aspire`) and switched the local Aspire tracing AppHost to use Aspire Dashboard’s Telemetry API directly without Jaeger/Docker.

## v0.3.14 — 2026-12-18

### Shareable run links and scenario results

- Added **Copy link** for runs, filtered scenarios, individual bees, calls, logs, runtime data and traces. Trace links can reopen a focused branch and a pinned span.
- Scenario cards now use one font size for fast, slow and failed percentages. Outcomes with no bees disappear and the remaining values share the row equally.
- DuckDB recovers interrupted runs on startup. Run history refreshes when switching runs.

## v0.3.13 — 2026-12-17

### Full-viewport traces workbench

- Redesigned the Traces view into a full-width, full-height master-detail workbench with a collapsible saved-traces left rail, quick `All` / `Failed` / `Slow` filter chips, and an independent waterfall + inline span inspector split.
- Tightened trace waterfall rows, bars, and saved-trace rail entries to fit roughly twice as many spans and traces on one screen.

## v0.3.12 — 2026-12-17

### Trace percentiles, workspace search and cleaner scenario cards

- Added trace percentile comparison, inline span details, header search, and unified workspace controls.
- Refreshed scenario and plan cards with a flat surface, uniform 1px hairline border, no header gradient, and a simplified footer showing only the bees count.
- Renamed the run Overview view, breadcrumb, and navigation tab to **Scenarios**.

## v0.3.11 — 2026-12-15

### Scenario chart hover magnification

- Clicking a stacked bar or single bee on the scenario bar chart now keeps the Dock magnification lens active while the pointer stays over the chart, instead of dropping the zoom on click.

## v0.3.10 — 2026-12-15

### Scenario and bee logs

- New runs save startup and teardown messages once per scenario entry. Open a bee’s Logs tab to see them under **Shared scenario logs**. The bee’s log count and copied text include only its own messages.
- The **Outside steps** filter shows messages emitted outside a step. The bee’s Steps tab also groups its own messages there.
- All log levels stay visible, including those with zero messages, so the scenario buttons stay in place as you switch scenarios.

## v0.3.9 — 2026-12-15

### Plan layout and parameter scrolling

- The plan editor centers up to four scenario cards per row and caps the content width at 96 rem. Opening the settings panel uses the same grid rules, so it can no longer increase the column count.
- The duration picker stays within the viewport when opened near the bottom of the screen.
- Scrolling past the end of the parameter list or duration picker leaves the underlying page in place.

## v0.3.8 — 2026-12-15

### Scenario settings and plan cards

- Plan cards now show individual values under named and nested groups. Use `[HideOnCard]` on a property or nested group to include its fields in the “more values” count. All settings remain editable.
- The editor stacks grouped controls, places help above each input and previews five lines of Markdown with **Show more** for longer descriptions.
- The duration picker offers more presets and buttons to add a millisecond, second, minute or hour. Cards show mixed durations such as `1 min 1 sec`.
- The spawning panel groups the pattern, rate and in-flight limit. The limit switch, slider and number field share one row.
- Try the [Catalog browse example](examples/catalog-browse.cs) to explore the new settings without calling an external service.

## v0.3.7 — 2026-12-14

### Live Run Bar & Workspace UI Polish
- **Compact live run bar:** Moved icon-only **Pause / Resume** and **Stop** buttons to the left of the Overview run bar beside **Elapsed**, and compacted the right-hand stats (`In flight`, `Bees/min`, `Failed`, `Slow`) so they take up less space on both desktop and mobile.
- **Dock overview handles:** Hovering or dragging the left/right resize handles of the scenario Dock overview strip now shows the `ew-resize` cursor (`grab` inside the window, `pointer` outside).
- **Consistent workspace controls:** Styled the `/calls` **Endpoint overview** button to match the neutral dark-slate active-row aesthetic across the app, and removed redundant `steps` icons from the scenario `Step` column header and `Steps` tabs.

## v0.3.6 — 2026-12-14

### Trace Explorer, Historical Run Navigation, Parameter Editor & Duration Picker
- **Trace explorer & search (brain 0089):** Wait/delay-only steps stay neutral instead of showing as slow, each service keeps a distinct colour, selected bees offer step isolation to jump straight to slow steps, and Go-to search supports direct trace ID lookup.
- **Historical runs during live runs (brain 0090):** Opening a historical run while another run is active keeps the historical result selected through pause, resume, tab changes and stop, with a prominent **View live** shortcut in the header and Runs page.
- **Calls overview & Environment cloning:** Promoted the Calls p50/p95 overview navigation above endpoint filters, added a **Clone** button to Environments (with unique copy naming and safe direct-visit loading), and added a delay-only step to the Aspire tracing example.
- **Scenario descriptions & parameter editor (brains 0091–0093):** Added Markdown scenario descriptions (`WithDescription` / `Description`) shown in the editor and run inspector, `[Advanced]` and `Display(GroupName = ...)` parameter sections, unified form input/select styling, and `TimeSpan` / `TimeSpan?` controls with unit selection, `[Range]` bounds, and a custom popover stopwatch `DurationPicker`.

## v0.3.5 — 2026-12-13

### DuckDB retention, network tracing and workspace updates
- The Plans page shows scenario counts, rates, durations and draft or running status. Configure a draft at `/plans/edit` while a run is active without changing the running test.
- Run pickers and comparisons show fast, slow and failed bees in compact bars. Workspace actions use consistent button colours and highlight the active row.
- Trace details now anchor to the hovered span bar.
- The tracing example adds presets and sample environments and selects Local Jaeger by default.
- Sampled HTTP call spans now include DNS, TCP, TLS, connection pool and HTTP milestones by default when tracing is enabled. Set `Tracing__NetworkEvents=false` in the host or CLI to [disable network events](docs/tracing.md#http-network-milestones). Slow-call timing is unchanged.
- DuckDB retention rechecks usage after a checkpoint and commits each cleanup stage per run atomically. Existing databases drop Beesharp’s secondary indexes on startup to avoid ART maintenance during bulk deletes.

## v0.3.4 — 2026-12-12

### Workspace Navigation, Trace Explorer & UI Polish
- **Workspace navigation & run history (brain 0083):** Reorganized navigation into a collapsible workspace sidebar (Runs, Traces, Compare, Experimental; Plans, Scripts, Environments) with breadcrumbs, run-scoped tabs, clickable full-row run history table, and multi-run comparison heatmap.
- **Downstream trace explorer (brain 0086):** Added `/traces` waterfall view with speed-coloured spans (fast / slow / failed), ancestor slow/failed child indicators, Collapse/Expand all & per-span subtree controls, inline Focus branch + `← Back` navigation, dwell speech-bubble span popover, clipboard export (including `TraceId`, `ParentSpanId`, and inherited `beesharp.*` attributes), and live `Go to bee #` lookup.
- **UI & mobile fixes:** Fixed offline banner offsets, left-anchored mobile drawer styling & hamburger toggle, inline Environments Escape handling, Compare quick-range deduplication & mobile heatmap sizing, and seeded `Local Jaeger` environment in the tracing Aspire AppHost.

## v0.3.3 — 2026-12-09

### Scenario Cards, Bee Search & Unfolded Bar Width
- **Scenario card outcome breakdown:** Overview scenario cards now display `% fast` as the headline figure alongside a segmented fast / slow / failed health bar and clickable legend counts.
- **Top-bar bee search ("Go to bee"):** Added a "Go to bee #" search popover in the desktop top bar (and in the mobile drawer / More sheet) that jumps directly to a bee by sequence number, including when already viewing that scenario.
- **Wider unfolded bee bars:** Raised `BeeBars.MaxBeePx` from `48` to `76` (and `.bar-hit` `max-width` to `96px`) so zoomed-in unfolded bars can grow wider.
- **Tracing example 5-scenario preset:** Added `examples/tracing/beesharp/shop-mix.json` (`Shop mix (5 scenarios)`) and updated `Beesharp.Tracing.E2E.AppHost` to copy all `*.cs` and `*.json` files from the example folder.

## v0.3.2 — 2026-12-08

### Wire-Level HTTP Call Timing
- **Raw HTTP request timing via `System.Net.Http` `EventSource` (`HttpWireTimingTracker`):** Measures HTTP call duration from `RequestContentStop`/`RequestHeadersStop` → `ResponseHeadersStop` (falling back through `RequestHeadersStart` → `RequestLeftQueue` → `RequestStart` → handler timestamps for mock handlers or early failures), excluding DNS lookup, TCP/TLS handshake, connection-pool queue wait, client-side request upload, and outer/inner `DelegatingHandler` overhead.
- **Hot-path hardening & memory efficiency:** Uses integer `EventId` dispatch, `ReferenceEquals` source filtering, `Volatile` timestamp access for ARM64 safety, `.ConfigureAwait(false)`, zero-allocation `Stopwatch.GetTimestamp()` / `Stopwatch.GetElapsedTime(...)`, and a bounded `ConcurrentQueue<WireTimingScope>` pool (capped at 512 idle scopes, recycled only on normal completion).

## v0.3.1 — 2026-12-02

### Configurable Trace Sampling & Selective Trace Fetching (brain 0079)
Beesharp now honours standard OpenTelemetry trace sampling settings so you can control cluster-wide trace volume from a single setting while keeping post-run trace fetching accurate:

- **New sampler configuration** (`Tracing:Sampler` / `Tracing:SamplerArg` and `OTEL_TRACES_SAMPLER` / `OTEL_TRACES_SAMPLER_ARG`; `Tracing:*` takes precedence over `OTEL_*`):
  - Supports `always_on`, `always_off`, `traceidratio`, `parentbased_always_on` (default), `parentbased_always_off`, and `parentbased_traceidratio`.
  - Setting only `OTEL_TRACES_SAMPLER_ARG` / `Tracing:SamplerArg` (e.g. `0.1` for 10%) defaults to `parentbased_traceidratio`.
  - Applies both when OTLP export is enabled and when OTLP export is off (via `BeesharpTracing`'s fallback listener).
- **Non-overriding `PropagationData` fallback:** `BeesharpTracing`'s built-in `ActivityListener` now yields to the OpenTelemetry SDK sampler (`ActivitySamplingResult.PropagationData`) whenever a `TracerProvider` is active, instead of forcing 100% recording. Unsampled bees still propagate a valid W3C `traceparent` with the sampled flag cleared (`0`) so downstream `parentbased_*` services drop them too.
- **100% hit-rate trace fetching:** Exposed `ActorTrace.IsRecorded` and omitted `TraceId` / `SpanId` on unsampled bees and calls. Background trace fetching (`TraceStore.Url`) skips unsampled bees automatically instead of querying Jaeger for dropped traces, and the UI/CLI no longer display dead trace links.

### Cascading Slowness Thresholds & Plan Setting Tooltips (brain 0078)
- **Three-level cascading slow-call thresholds:** per-call / per-endpoint rules in code → `ScenarioRunConfig.SlowThresholdMs` (UI & preset) → scenario code default → `LoadPlan.SlowThresholdMs` (UI & preset) → automatic `2× typical` rule, resolved via `LoadPlan.EffectiveThresholdsFor(...)`.
- **Overview & `/calls` UI:** Added `Slow above` controls for both the load plan (`Run Limits`) and individual scenarios (showing the inherited source: `Code`, `Plan`, or `Auto (2× typical)`), inline `InfoTip` help tooltips shared with CLI `--help` (`PlanSettingHelp`), and target lines on `/calls`.
- **Warmup median fix:** `CallTypicals.Add` now refreshes the median on every sample while `Count <= 20` instead of freezing samples #5–#10 to sample #1.

### Scenario UI & Agent Bridge Polish
- **Step click focuses the bee's Steps tab:** Clicking a step name in the Scenario page's left-hand step track now switches the selected bee to the **Steps** tab, expands that step, highlights it, and scrolls it into view (instead of navigating away to `/logs`).
- **Agent CLI & Spotlight improvements:** `beesharp agent connect` auto-detects the harness label (`Antigravity`, `Claude Code`, `Codex`, `Cursor`, `VS Code`, or `BEESHARP_AGENT_LABEL`); spotlight highlights now auto-select target rows, anchor the popover caret to the element, and render markdown bullet lists.

## v0.3.0 — 2026-11-29

### Harness-Agnostic CLI Agent Bridge (brain 0076)
Replaces the built-in server-side LLM loop (`Beesharp.Ai` / `Microsoft.Extensions.AI`) with a lightweight, multi-user CLI bridge so any AI coding harness that can run shell commands (Antigravity, VS Code Copilot, Claude Code, Codex, OpenCode, Cursor) can attach to a local or remote Beesharp browser session with **zero plugins and no MCP server required**:

- **Multi-user token-scoped sessions (`/api/agent/*`):** isolated per-user sessions with 256-bit bearer tokens (auto-pairs on `localhost`; explicit `--session` / `--token` or one-click `?agentSession=&agentToken=` join link on LAN/remote/Kubernetes servers, plus optional `--readonly` mode).
- **Kubernetes & reverse-proxy safe:** 25 s SSE `: keepalive` heartbeat on `/stream`, `X-Accel-Buffering: no`, and 45 s per-poll slices on `beesharp agent wait` (staying under standard 60 s Ingress timeouts).
- **New `beesharp agent` CLI commands** (documented in [docs/cli.md](docs/cli.md)):
  - `connect` — pair with a local or remote Beesharp server (allows self-signed dev certs on `localhost`).
  - `wait` / `events` — long-poll indefinitely (`--timeout 0`, default) or read pending browser messages, card action clicks, and cooperative `cancel` events.
  - `screen` — inspect the active browser tab's current route, loaded run, selection, and mounted semantic `data-ui-target` domain IDs (never raw HTML).
  - `progress` — update the live working status line in the browser (`Sent…` → automatic `Received by <agent> — working…` → custom step updates).
  - `reply` — push markdown replies, server-resolved `ViewCard`s (`--card`), clickable follow-up action buttons (`--button`), and UI refresh areas (`--changed`).
  - `navigate` / `highlight` — steer the browser (`--run <id>` loads historical runs first; `Follow` toggle lets users choose auto-navigation vs. jump chips) and spotlight domain targets (`scenario:{n}`, `bee:{seq}`, `call:{callKey}`, `endpoint:{name}`, `shutdown`) with multi-line popover cards supporting formatted fenced code/log blocks, `Show more` / `Show less`, and `✕` / `Esc` dismiss.
  - `disconnect` — detach and clear the saved CLI profile.
- **Improved Agent UI (`AssistantPanel`):**
  - Server-side chat transcript history (`GET /api/agent/sessions/{id}/history`) + `localStorage` session restore across reloads and tabs.
  - Cleaner decluttered header (`● <Harness>` + `⋯` menu on mobile) and unified composer with cooperative **Stop**.
  - Compact floating bottom popup on mobile (`<= 860 px`) with optional full-screen toggle (`⤢` / `⤡`) and automatic close on navigate/highlight.
- **Breaking change:** removed `Beesharp.Ai`, `Beesharp.Ai.Contracts`, `Microsoft.Extensions.AI*` NuGet dependencies, and `AI__*` environment variables (`AI__Model`, `AI__ApiKey`, `AI__Endpoint`).

### Configurable DuckDB Size Limit & Tiered Retention (brain 0077)
- Added `Storage:MaxSizeMb` (`Storage__MaxSizeMb`, default unlimited) to bound DuckDB disk usage on long-running hosts and Docker/Kubernetes deployments.
- **4-tier cleanup** on older non-pinned runs down to an 80% watermark:
  1. Trim `ok` bee logs (keeping failed, slow, host, preflight, and shutdown logs).
  2. Drop optional `calls.headers_json` and fetched trace spans.
  3. Snapshot per-endpoint aggregates into `run_call_summaries` and drop raw `calls` + excess logs while keeping charts, `/calls` overview, and capped failed bee logs.
  4. Delete oldest runs completely and GC unreferenced source blobs.
- **Progressive live shedding** if a single active run overshoots `MaxSizeMb` (>100% / >115% / >135%) so live runs finish cleanly without filling the host disk.
- **Startup compaction** to reclaim physical `.duckdb` file space safely with free-disk checks and atomic swap.
- Runs record a `trimmed_flags` bitmask surfaced in the UI, REST API, and CLI.
