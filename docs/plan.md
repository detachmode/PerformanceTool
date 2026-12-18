# Plan / backlog

Things we want to build next. When an item is implemented, record the decisions in `docs/brain/` and remove
or tick the item here.

## Current phase: UI drafts (user decision)
Until the user is happy with the UI/UX, we build **UI drafts only, with fake data** (no real runner or storage
work). The drafts are now the main pages of the Blazor WebAssembly client (`/`, `/editor`), driven by `FakeRunSource`; they are published to GitHub Pages. Iterate draft → screenshot → user feedback.

## Agent queue

- **Done (2026-12-18)** Search traces by scenario, compare bee and span timing, and keep selected spans visible ([0102](brain/0102-trace-context.md)).
- **Done (2026-12-18)** Copy links to a run, filtered scenario, bee, calls, logs, runtime data or trace with a pinned span ([0101](brain/0101-run-links.md)).
- **Done (2026-12-17)** Shared buttons and pickers, header search for bees and trace IDs across runs, and page filters ([0100](brain/0100-workspace-search.md)). Trace details show all attributes inline ([0099](brain/0099-trace-percentiles.md)).
- **Done (2026-12-17)** Jump to endpoint percentile examples and compare the selected trace branch with the original ([0099](brain/0099-trace-percentiles.md)).
- **Done (2026-12-17)** Compact span preview and pinnable trace inspector with timing breakdown, context and copy actions ([0098](brain/0098-span-inspector.md)).
- **Done (2026-12-17)** The run overview uses the same responsive scenario grid as the plan editor ([0097](brain/0097-scenario-grid.md)).
- **Done (2026-12-15)** Shared startup and teardown logs, bee logs outside steps and stable level filters ([0096](brain/0096-scenario-logs.md)).
- **Done (2026-12-15)** Wider plan editor with up to four cards per row, contained parameter scrolling and viewport-safe duration picker ([0095](brain/0095-plan-grid.md)).
- **Done (2026-12-15)** Stacked parameter groups, description previews and grouped plan card values with optional hiding ([0094](brain/0094-parameter-cards.md)).
- **Done (2026-12-14)** TimeSpan sliders with unit selection, declared bounds and custom picker in generated parameter editors ([0093](brain/0093-duration-parameters.md)).
- **Done (2026-12-14)** Named parameter groups, optional durations and shared input and dropdown styles ([0092](brain/0092-parameter-sections-and-controls.md)).
- **Done (2026-12-14)** Grouped parameters and quieter help in the code editor, with Markdown descriptions in the editor and run views ([0091](brain/0091-scenario-descriptions.md)).
- **Done (0090)** Open historical runs during a live run and return via the live status button or Runs page ([0090](brain/0090-history-during-live-runs.md)).
- **Done (2026-12-12)** 3D performance investigation with camera gestures, playback, endpoint comparisons and load analysis ([0085](brain/0085-performance-views.md)).
- **Now (C, user request 2026-11-28):** one card look for the Overview's scenario cards in view and edit mode: same rounded corners, same header (name, subtitle on the next line), and a slight centered radial gradient behind the header so it stands out from the rest of the card (the user overrides brain 0018's "no gradients" here).
- **Done (D, user request 2026-11-27):** non-linear duration slider (`DurationScale`, `Shared/DurationSlider`), value as time, typed forms, unit marks, usual-durations menu (0073). Screenshots `docs/screenshots/2026-11-27-duration-slider/`.
- **Done (2026-11-27, user):** bluish dark theme in Grafana's tones (`--bg #181b1f`, `--panel #22252b`, `--panel2 #2c3038`, cool text and borders), preflight/shutdown strips back above the cards.

### Open tasks (handover 2026-11-27, from a desktop UI test pass and the V/W/X agents)
Not yet agreed with the user one by one: propose, let the user pick, then work one at a time (brain 0020). How to test: AGENTS.md; run the host with
`Storage__Provider=Memory ASPNETCORE_ENVIRONMENT=Development dotnet run --no-launch-profile --project src/Beesharp -- --Urls http://127.0.0.1:<port>` (appsettings forces https:7050),
Fake mode via the top bar "Live ▾" (`.mode-runs-menu`), `?stepcount=8,14` for many steps; Live presets "Funny jokes"/"Funny two" run without external services; `tests/e2e/layout-sizes.mjs` after layout changes.
Editing a scenario (user asked for these):
- **E1 Make finishing an edit obvious.** Two "Done" buttons mean different things (the settings panel's closes the panel, the page's ends edit mode). Idea: sticky bar "Editing plan · unsaved changes to preset X · Discard / Save to preset / Done"; rename the panel's button "Close".
- **E2 Show what changed** in edit mode (changed values, preset marked modified).
- **E3 Parameters panel looks patchy (user dislikes it):** "Scenario & Spawning" is one box, every parameter its own box with other padding; sliders don't line up; "Item count" shows a bare number while others have inputs; the name shows three times. One flat list with section headings, label column, slider + input in fixed columns.
- **E4 Units and range:** "Delay 500" has no unit; min/max of sliders are not shown.
- **E5 "Steps (URLs)" list** shows every URL twice (input plus preview line).
- **E6 Below 860 px** the settings panel overlays the page and covers the page's Done button.
- **E7 Load parameters from a stored or imported run** (user asked 2026-11-27): a run's "Setup" shows the plan it ran with (`runs.plan_json`), read only, also for imported runs, and "Load into current plan" copies it into the current plan (never into a preset). Against today's scenario definitions: a parameter added since uses its default (shown), one removed since is dropped (shown), an entry whose scenario is unknown is shown with its stored values but not loaded. Draft: `docs/demos/plan-editing-draft.html`.
Bugs:
- **B1** Loading another preset while a finished run is shown: the title shows the new preset but the cards still show the previous plan's run.
- **B2** Bees/min shows nonsense at the very start of a run (e.g. "4512 / 100" in the first second).
- **B3** Fake mode simulates a new run on every page load (finished count changes between visits).
- **B4** Live mode: a full reload loses the loaded stored run, so `/logs?open=…` says the bee is not in the loaded run.
- **B6** CI flake: `Beesharp.Tests.HostTraceEndpointsTests.A_run_that_fetched_traces_…` (line 92, `view.Found` false) failed once on CI after `WaitUntilFinishedAsync`: the run says Finished before the trace fetch's final pass is stored (see the U follow-up "Finished before the final values are stored").
- **B5** `Beesharp.Tracing.E2E.Tests` fail about half the runs in a full `dotnet test` (404 on `/api/runs/{id}/bees`, or "tracing stack did not come up"); pass alone. Find the race.
Coming back / scroll (brain 0069, 0070):
- **S1** Phone: coming back to the Logs list lands far from the remembered row (row 245 became 81); the row is saved correctly, restore in `VirtualList.razor.js` misses.
- **S2** Desktop Logs: each extra open/close of the bee panel drifts the list by about one line.
- **S3** Calls: a call beyond the 1000th of an endpoint can't be reached (`CallAnalytics` clamps at 1000, "Load more" deepens the same window); page by offset.
- **S4** Calls: the endpoint-list scroll restore gives up after ~1 s if the list is not tall enough yet (seen once after a reload; likely in Live with a slow first load).
Overview steps (brain 0071):
- **O1** A folded group's counts open the group, not its bees; one click to the bees needs a step range in `StepFilter` and in `failedStep=`/`nowStep=`.
- **O2** Live: a card whose steps are not known before the first run status grows once at run start (needs declared steps from the catalog).
- **O3** Uneven groups (8 steps fold into 2, 2, 1, 1).
Look and labels:
- **L1** (Dropped by the user 2026-11-27) Red and amber dominate the charts: with the Slow filter or an all-slow scenario the chart is a solid wall of amber, and "100.0 % ok" next to all-amber bars reads contradictory. Idea: quiet normal bars, softer red/amber, full strength only for selected/hovered.

- **Done (L2 to L5, user approved 2026-11-27, brain 0072):** one commit each. L2 readable faint controls (the "⋯" icon was squeezed to 6 px, disabled controls legible, `--faint` lighter, hints and card icons muted); L3 clear labels (Start run with a quiet "Preflight: file" note, "+ Preflight", "Failed bee ‹ ›" with tooltips, a step name opens the logs of that step); L4 the bee's Calls tab keeps the end of a call name (`Format.CallNameParts`, wider name column); L5 the mode menu is rendered once (`PhoneState.IsCompact`). Screenshots `docs/screenshots/2026-11-27-labels-l3-l5/`.
- **Done (X, user approved 2026-11-27, brain 0071):** a calm overview while a run goes. X1: steps fold by position (groups keep their Now/Failed sums, never unfold by themselves), so the cards keep their height (measured 6 to 7 distinct heights per card before, 1 after); X2: the run bar stays in place while a run goes, preflight/shutdown strips sat below the cards (moved back above by the user, 0071 update; cards moved 82 px at the start before, 0 after). Screenshots `docs/screenshots/2026-11-27-calm-overview-run/`.
- **Done (W1, user approved 2026-11-27, brain 0069):** a shared bee side panel (`Scenario/BeePanel` in a right panel on desktop, the bottom `Sheet` on the phone, Back or ✕ closes it).
  Logs page: clicking a bee in a log line opens the panel instead of changing the log filter (list, filters and scroll stay). The bee column's tab (Steps / Logs / Calls)
  is in the address so Back returns to it. Edit mode on the Overview survives leaving the page and coming back.
- **Done (W2, user approved 2026-11-27, brain 0070):** the Calls page keeps its state: the selected call in the address (`&call=`, stable key bee.step.rep.offset, "Load more" depth loaded as far as needed), endpoint list and call list keep their scroll on Back; "Open B…", the bee chip and bee numbers in the rows open the bee side panel
  instead of navigating away; clicking a call in a bee's Calls tab shows where you came from ("‹ B4668 · Checkout", `&origin=`) on the Calls page.
- **Done (V, user feedback 2026-11-27, from a UI test pass; brain 0068):** one commit each:
  V1 failed is red, not orange, on the overview card chart (`.sc-chart i.bad` blends coral at 62% opacity into brown-orange);
  V2 long lists scale (100 presets, stored runs, environments, scripts, scenarios in a plan): menus scroll with their actions kept reachable, sensible button order;
  V3 layout holds at every window size (side panels, settings panel, bee column, Try column, player bar, top bar);
  V4 the Calls page's selected call reads well, the duration distribution is smaller.
- **Done (user feedback):** scenario settings in a side panel / phone sheet, float parameters as slider + number input (0066).
- Done: …, player bar (0027), stable clicking (0026).
- **Done (A):** data side of 0028: retention priority (drop successful first), error dictionary, failed→slow→ok
  ordering and outcome-coloured actor numbers in the Logs popup.
- **Done (B):** popup chart, 0023 update 3: side list instead of nested scroll, group counts in the hovered bar,
  brush-to-zoom with live data, settings panel (zoom strength, max bars), live actors finishing while hovering;
  outcome-coloured actor numbers and ordering in the popup.

- **Done (C):** player bar polish + drill-down counters (0027 update 2, 0029).

- **Done (D):** editor fixes: change detection while typing, missing scrollbars (0019 update).
- **Done:** green card outline when no failed/slow (0018 update).

- **Done (E):** compact statistics on the overview cards (0030); card figures open the popup unfiltered until the popup gets a pre-filter.

- **Done (F, user feedback):** touch gestures on the popup chart (0031): tap selects, hold then drag magnifies, pinch zooms the time range, a swipe scrolls.

- **Done (G, user feedback):** group bars look different from single-actor bars (0032): lighter fill, outline, count badge.
- **Done (H, user feedback):** sideways swipe pans the zoomed time range on touch (0031 update 1).

- **Done (I):** environments (0033): top-bar dropdown, Configure popup, `{{Key}}` placeholders with editor hints, fake data; server `EnvironmentStore`, `/api/environments` (list/get/put/delete) and run-start resolution. Open: the client `ApiEnvironmentSource` (stub), remembering the active environment across reloads, secret flag (Proposed only).
- **Done (J, user feedback):** smooth panning with stable groups, no tap-and-hold, sideways swipe magnifies, edge panning (0031 update 2).
- **Done (J2, user feedback, same agent):** overview strip showing the viewed area (0035).
- **Done (J3, user feedback, same agent):** previous/next failed works with zoom and groups (0036).
- **Done (K):** spawning pattern per scenario entry: linear or bursts (0034), fake data; the server `LoadRunner` supports it too.
- **Done (L, user feedback):** popup chart polish (0037): caret under the selected bar instead of the purple block, magnifier only on the axis strip and sideways swipe on the bars scrolls the zoomed timeline, striped make-up on highlighted groups, even gaps between bars.
- **Done (M, user feedback):** zooming into a burst unfolds it into single actor bars, with a quiet "burst · N actors" label (0038).
- **Done (M2, user feedback):** the fake data starts with a 30 minute finished run (0039).
- **Done (M3, user feedback):** overview strip over the whole width, muted red/amber marks of failed and slow actors, always visible (0035 update 1).
- **Done (N, user feedback):** popup chart navigation bullet proof (0040): no zoom on swipe (root causes fixed), bursts unfold as soon as they fit, redesigned overview strip, persistent selection pill. Open for the user: review the Proposed design and the verdict on compressed time gaps.
- **Done (O, user feedback):** slowness as a colour gradient from green at typical time to amber (0041): ratio per actor (one byte), four steps, groups take their worst actor, "1.3x typical" drills down to the calls. Open for the user: review the Proposed details.
- **Done (P, user feedback):** a burst that does not fit splits into even groups (nice sizes 1, 2, 5, 10, ...) that refine while zooming until every actor has a bar; failed and slow actors stay in their group, previous/next failed steps group by group (0043). Debug URL `?burst=100`.
- **Next (Q, user feedback):** the lilac selection marker as one robust piece (0044).
- **Done (T, user feedback):** bees in flight when a run is stopped are kept as canceled, with their logs and calls (the cut-off call is failed), shown and counted like failed, error "Canceled: run stopped" (0053). Follow-up: bee polling by list position instead of highest sequence.
- **Done (U, user request):** module split (0054), after T, in steps U1 (rename + Contracts; **done**, see 0054 notes), U2 (Engine, Scripting, Storage; drop SQLite; **done**, see 0054 notes), U3 (command-line tool, `docs/cli.md`; **done**, see 0054 notes), U4 (client folders by topic, one test project per project; **done**, see 0054 notes). Follow-ups: split `ScenarioDetailDialog.razor`, `Overview.razor` and `dock-magnify.js` into smaller pieces; the run state says "Finished" before the final values are stored (tests wait with `WaitUntilFinishedAsync`; consider setting Finished after the storage writes).
- **Done (S1, user request):** Environment tab UI draft with fake data (0052): static values of the selected environment, run bag and entry bags, live updates while running, final values for finished runs.
- **Done (S2, user request):** shutdown program that always runs at the end (0052) and runtime data (run bag, entry bags, writer tracking, final values in run storage) in the server runner; Environment tab works in Live mode. Preflight and shutdown results + logs are persisted with the run (DuckDB + InMemory), shown as collapsed strips on Overview, and queryable on `/logs`. Follow-up: assistant tools for runtime data (with secret masking).
- **Done (R, user request):** AI assistant (0047-0051), in three steps:
  - R1 (done): the server owns the Live plan and presets (plan workspace + REST, `PresetStore`); `ApiRunSource` uses them.
  - R2 (done): `src/Beesharp.Ai.Contracts` + `src/Beesharp.Ai` (Microsoft.Extensions.AI, env var config `AI__*`, ports,
    tools (no approval, 0048), sessions, `AddBeesharpAi`/`MapBeesharpAi`); host adapters; tests with a fake `IChatClient`.
  - R2/R3 also: show tools and chat cards (0049): logs box with Show more full screen, bees, bee, scenario/run, plan changes, and picked bees together on one time line like the popup chart (0049 update 1).
  - R3 (done): chat side panel in the client (Live mode only, only when configured), screenshots against a local
    OpenAI-compatible stub.

- **Done (V, user request):** scenario steps UI draft (incl. a step that repeats; screenshots in `docs/screenshots/2026-11-22-scenario-steps/`) with fake data (0056): stepper in the bee detail, "step N of M" for bees in flight, failed step, bees failed per step in the scenario popup.
- **Done (W, user request):** scenario steps backend + Live mode (0056): C# 15 `union` step machine (`Scenario<TParameters, TStep>`, `Scenario.DefineSteps`), automatic HTTP call recording in load runs, DuckDB schema v2 migration, REST/CLI/AI/Client Live wiring, and `src/Beesharp/scripts/checkout-steps.cs`.

- **Done (X, user request):** UI polish (2026-11-23): one calm look, new overview cards, step list (0056), fixes; screenshots `docs/screenshots/2026-11-23-ui-polish-review/`.
- **Done (Y1, user decision 0059):** the scenario as its own page `/scenario/{n}` (three columns: steps, chart and bees, the selected bee on the right) instead of the popup; the assistant's bee set keeps a dialog around the same view; Live mode no longer loses bees that finish out of order; screenshots `docs/screenshots/2026-11-24-scenario-page/`. Phone layout still to be drafted.
- **Done (Y2, user decision 0059):** Logs page (filter column with counts, full-width search, removable filter chips; Fake, live, finished and stored runs, server-side paging, counts and step filter via `GET /api/runs/{id}/logs/facets`), Editor (toolbar + Try column), Environment (one centred column), and a copy-all-logs button wherever logs show; screenshots `docs/screenshots/2026-11-24-logs-editor-environment/`. The logs popup is gone (entry points link to `/logs?...`). Follow-up: preflight and shutdown output is not stored with a run, so a stored run shows no program output (see 0059 implementation notes).
- **Done (Z, user request 0060):** Calls analysis page (`/calls`, 2-column master-detail with duration-over-time chart, clickable histogram, ad-hoc ms filter, slow-first call list + raw URL inspector), automatic tracking across all `HttpClient`s (`DiagnosticListener` + `IHttpMessageHandlerBuilderFilter` + `RecordingHttpHandler`), auto-detected endpoint normalization + adaptive slug collapse (`EndpointNormalizer`, `EndpointGrouper`), and per-scenario/per-call slow thresholds (`CallThresholds`, `.SlowAbove(...)`, `ctx.CallScope(...)`) unified with `2× typical` in both Live and Fake mode. Screenshots `docs/screenshots/2026-11-24-calls-analysis/`.

- **Done (Y3, user decision 0059):** the phone layouts (up to 760 px wide, or a phone turned sideways): bottom tab bar, slim run bar above it (sheet with the full player), top bar with title and mode, ⋯ for environment/settings; overview full cards; scenario page as tabs Steps · Chart · Bees (`?tab=`), the bee as a bottom sheet (`?sheet=1`, Back closes it); Logs with search, chips and a filter sheet; Editor as tabs Code · Try; Environment in one column. Screenshots `docs/screenshots/2026-11-25-phone-layouts/`.
- **Done (AA, user request 0063):** every actor is the root of its own distributed trace (actor → step → call spans, sampled `traceparent` to the services under test on all three HTTP paths), trace and span IDs stored per call (DuckDB schema 5, REST, exports) and shown in the call inspector and the bee's Calls tab, optional OTLP export (`Tracing:OtlpEndpoint` / `OTEL_EXPORTER_OTLP_ENDPOINT`) in the new `Beesharp.Tracing` module. Screenshots `docs/screenshots/2026-11-25-trace-parent/`. Next (not started): fetch a trace by ID from Jaeger/Elastic (`examples/tracing`) into the call inspector.
- **Done (AB, user request 0064):** tracing end-to-end test on Aspire (`tests/Beesharp.Tracing.E2E.Tests`, own OTLP receiver, no Docker) and CI validation of `examples/tracing/compose.yaml`; the compose stack checked by hand in Jaeger and Kibana (`docs/screenshots/2026-11-25-tracing-stack/`).
- **Done (AC, user decision 0065):** Beesharp fetches the services' traces of selected bees (failed, slowest and typical calls per endpoint) from Jaeger in the background into the run (new module `Beesharp.TraceStore`, configured in the Environment: `TraceStore.Url/Kind/Token`; DuckDB schema 6, export bundles, `IRunStorage`), one trace engine `TraceAnalytics` in Contracts, REST `/api/runs/{id}/traces/{key}` and `/hotspots`, CLI `beesharp runs trace` and `runs hotspots` (exit code 3 when a trace is not stored), trace IDs in `runs calls --slowest` and `runs bee`, the fetcher's logs in the run's host logs, and an Aspire end-to-end test with a Jaeger-like receiver. Next (not started): Elastic adapter behind the same `ITraceStore`, the UI (trace view in the call inspector, hotspots on `/calls`), assistant tools.
- **Done (AD, user decision 0067):** `/calls` overview chart (`CallsOverviewChart.razor`, `CallsOverviewScale.cs`) — horizontal p50 vs. p95 bar comparison across all endpoints, autoscaled to max, 50 ms default target line (with scenario default & inline `?target=` override), green→greenish-yellow→amber bar colour for slowness, red failure pill for failed calls, pinned sidebar Overview + mobile `Overview` tab, click row/pill to drill down. Screenshots `docs/screenshots/2026-11-26-calls-overview-chart/`.
- **Done (V1 to V4, user request 0068):** V1 failed bars, step numbers and chips read clearly red and slow amber (solid mixes instead of opacity, `--failed-bar`/`--slow-bar`); V2 long lists (about 100 presets, environments, stored runs, 30 scenarios): `Shared/DropMenu` for the Preset, mode/stored runs, Environment and Editor file menus (scroll inside, fixed header and footer actions, filter from 10 entries, current entry in view), scrolling pickers with filter, fixed-height Environments dialog, Logs scenario filter, cancel-before-primary button order; V3 layout at every size (settings side panel fills the height, column kept in edit mode so the grid never reflows, `--player-h`, top bar collapses at 1000 px, `tests/e2e/layout-sizes.mjs`); V4 Calls page: compact duration distribution beside the over-time chart and a detail column for the selected call. Screenshots `docs/screenshots/2026-11-27-ui-scaling-layout/`.

Open questions for the user (ask one at a time): what counts as "slow"; duration summary; call grouping.

## Done
- [x] Workspace navigation, active run indicator, history table, run comparison, settings and inline scenario inspection (0083).
- [x] Reuse completed Calls results and group retained simulation calls once per store revision (0084).
- [x] Blazor Server app with a live bar chart, one bar per execution (brain 0001, 0002)
- [x] Scenarios defined in code, mixed with parameters and runs per minute (brain 0003, 0004)
- [x] Save/load presets (brain 0005)

## 0. Interactive UX (requirement, see brain 0006)
Everything that shows data is clickable, inspectable, filterable and isolatable.
- [ ] Click a bar → details panel for that execution (scenario, params, timing, status, error, bytes, start time).
- [ ] Click a legend entry / table row / scenario card → toggle that scenario; "only" (or Alt+click) isolates it.
- [ ] Click a stat tile (Errors, Dropped, p95…) → filter to the executions behind it (e.g. failed only, slower than p95).
- [ ] Filters for status code, success/failure and latency range; drag on the chart to select a time window.
- [ ] Active filters shown as removable chips; chart, stats and table all use the same filtered set.
- [ ] Bar hover: rich tooltip instead of the native `title`; highlight the same scenario's bars.
- [ ] Error grouping: click an error message → all executions with that error.
- [ ] Keyboard access (focusable bars/rows, Esc closes panels); works during a live run.

## 0b. Typed scenario parameters, generated editor (brain 0007), done
- [x] `Scenario<TParameters>` base; the 4 built-ins migrated (with new options: expected status, auth, think time, repeat, stop on failure).
- [x] Reflection metadata model, generated editor (text/multiline/URL/secret, toggle, enum dropdown, number,
      slider, duration, list, key/value, nested groups), DataAnnotations validation, JSON Schema (`/api/scenarios`).
- [x] Startup check for unsupported types; legacy presets still load.
- [ ] Per-field inline validation messages (today errors are listed above the stats).
- [ ] Conditional fields (e.g. show Token only when Scheme = Bearer).

## 0c. Live scenario tiles + Aspire-inspired restyle (requirement, see brain 0008)
- [x] Runner reports execution-started events and in-flight counts per entry.
- [x] Tile per scenario: chips, title, description, big value + unit, mini bar chart (last ~100 executions), error/drop badges.
- [x] Live overview grid during a run; a tile pulses or glows while its scenario is executing; target vs actual runs/min.
- [x] Click a tile → dialog with parameters, full chart, latency distribution, status codes, errors, recent executions.
- [x] Restyle the app (done except: collapsible left list, chart/table toggle; sort/group menus added) after the Aspire 17 Metrics page (flat purple-tinted dark surfaces, chips, small radius,
      toolbar with icon buttons, collapsible left list, group/sort menus). Re-validate the palette on the new surfaces.

## 0d. Overview + editor pages (brain 0011)
- [ ] Split into a lightweight **overview page** (scenario tiles with little Aspire-style box charts; click → existing details popup) and an **editor page**.
- [ ] Open: where runs are started/stopped; exact mini-chart style.

## 0e. Scenario logging (brain 0012)
- [ ] `ILogger` available to scenarios; new logging scope per run; tool records the logs.
- [ ] Persist logs locally with the run data (CI later: part of the full artifact).
- [ ] UI: log statements visible when inspecting a scenario (details popup). Draft with fake logs first.

## 1. Shared core + run bundles (prerequisite for 2 and 3, see brain 0009, proposed)
- [ ] Extract `Services/*` into `src/PerformanceTool.Core` (scenarios, plan, runner, presets, stats), used by web, CLI and server.
- [ ] Run bundle writer: `manifest.json`, `summary.json`, `results.ndjson(.gz)` (appended live), `summary.md`, `junit.xml`;
      JSON schemas with `schemaVersion`, documented in `docs/`.
- [ ] CI context auto-detection (Azure DevOps, GitHub Actions, local) and user tags.
- [ ] Shared data root (`PerformanceTool:DataDirectory`) with `presets/` and `runs/`; the UI writes every run as a bundle.
- [ ] UI run history: list, open a past run (same charts/tiles), compare two runs.

## 2. CLI for people, harnesses and pipelines (`perftool`)
- [ ] `src/PerformanceTool.Cli` as a .NET tool, `System.CommandLine`; `--json` everywhere; exit codes 0 ok / 1 thresholds failed / 2 invalid input / 3 run error.
- [ ] `scenarios list`, `presets list|show|save|delete`, `run --preset|--plan [--set entry.param=value] [--rate entry=N] [--duration] [--tag k=v]`.
- [ ] `runs list|show|executions|errors|compare|pull` with filters (commit, branch, PR, build, tag, preset, status; scenario, status code, error, min latency, time window, limit).
- [ ] Works locally (data folder) or remotely (`--server` / `PERFTOOL_SERVER`, `PERFTOOL_API_KEY`).
- [ ] `runs pull --from azdo|github --build <id>` downloads CI artifacts via `az` / `gh`.
- [ ] Document the CLI for agents in `AGENTS.md`.

## 3. Results server + API keys (proposal only, not decided)
- [ ] REST API in the web app: `POST /api/runs` (upload a bundle | start a remote run), `GET /api/runs` (filters, paging),
      `GET /api/runs/{id}` (summary), `/executions` (filters, paging), `/errors`, `/compare/{other}`, `/bundle` (zip).
- [ ] API keys: scopes `runs:read`, `runs:write`, `runs:execute`; hashed at rest; created/revoked in the UI; `Authorization: Bearer`.
- [ ] Storage: file system, then an Azure Blob Storage provider.
- [ ] Deployable image + docs (Azure Container Apps / App Service).
- [ ] Later: OIDC / workload identity federation for pipelines instead of static keys.

## 4. CI/CD integration (Azure DevOps first, then GitHub)
- [ ] **Azure DevOps (decided, brain 0010):** the CLI runs in the pipeline and publishes two artifacts per run:
      a full one (all logs and details) and a small summary one (overview, little data).
- [ ] Open: contents of the summary vs full artifact, names, retention, how results appear in Azure DevOps.
- [ ] Thresholds in the plan/preset (`p95 < 300ms`, `errorRate < 1%`, `dropped == 0`; global or per scenario) → exit code + JUnit.
- [ ] Azure DevOps: YAML template (run → publish artifact → PublishTestResults → upload summary → optional push to server → PR comment).
- [ ] GitHub: composite action / reusable workflow (artifact, `$GITHUB_STEP_SUMMARY`, PR comment, optional push).
- [ ] Container image with the CLI (ACR / GHCR).
- [ ] Baseline comparison: fail on regression vs last good run on the default branch.
- [x] CI for this repo itself: build + `dotnet test` on push (`.github/workflows/ci.yml`, brain 0014).

## 5. Agent integration (proposal only, not decided)
- [ ] `perftool mcp`: MCP server over the same API (list_runs, get_run_summary, query_executions, errors, compare_runs, list_scenarios, start_run).
- [ ] PR comment / summary always contains the run id and copy-paste commands for agents to drill down.

## Other ideas
- [x] Unit tests for `LoadRunner` scheduling, legacy preset loading and parameter specs (`tests/PerformanceTool.Tests`).
- [ ] Test project in CI.
- [ ] Ramp-up profiles (rate changes over time) instead of a constant rate.
- [x] `[Secret]` parameters are not stored in presets; `${env:NAME}` placeholders are kept and resolved at run time.

## Completed investigations
- [x] Open a comparison cell during a live run and inspect downstream spans in a waterfall or a 3D service view (0086).
- [x] Browse saved traces by run, bee, trace ID and selection reason (0086).
- [x] Check DuckDB usage after checkpoint before trimming and retire secondary bulk-table indexes (0088).
- [x] Optional network milestones on sampled HTTP call spans (0088).
- [x] Find a trace by ID, isolate step visits and distinguish slow downstream work from deliberate waits (0089).
