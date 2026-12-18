# AGENTS.md

Instructions for coding agents (and humans) working in this repo.

## Read & record decisions
1. Read `docs/brain/README.md` and the records for the area you are touching **before** making changes. Follow them or add a new record that supersedes them.
2. Use the domain terms from `docs/context.md` consistently in code, UI and docs.
3. Check and update `docs/plan.md` when starting or finishing backlog items.
4. Record non-obvious decisions (architecture, dependencies, data formats, trade-offs) in `docs/brain/NNNN-short-title.md`, add it to `docs/brain/README.md`, and commit it with the code.

## Project map (`Beesharp.slnx`, `net11.0`)
| Project | Role & rules |
|---|---|
| `src/Beesharp.Core` | Shared models, scenarios, `ActorTrace`. No ASP.NET, browser, or OTel SDK. `TrimmerRootAssembly`. |
| `src/Beesharp.Contracts` | **All** REST wire DTOs + shared analytics (`CallAnalytics`, `TraceAnalytics`, `TracePercentiles`). Never duplicate REST types. |
| `src/Beesharp.Client` | Standalone Blazor WASM UI. Folders by topic (`Pages/` = routes only; JS modules in `wwwroot/`; `html.phone` rules at the end of `app.css`). |
| `src/Beesharp.Storage` | `IRunStorage`, `InMemoryRunStorage`, JSON preset/environment stores. No ASP.NET or DB engine. |
| `src/Beesharp.Storage.DuckDb` | Default DuckDB storage (`data/beesharp.duckdb`) and run export. |
| `src/Beesharp.Scripting` | Roslyn compiler + scenario/preflight/shutdown script stores. |
| `src/Beesharp.Tracing` | **Only** project with the OpenTelemetry SDK; exports the `Beesharp` source only (never ASP.NET/HttpClient). |
| `src/Beesharp.TraceStore` | Background trace fetching (`JaegerTraceStore`, `TraceSelector`). |
| `src/Beesharp.Engine` | `LoadRunner`, `RunManager`, `PlanWorkspace`. No ASP.NET. |
| `src/Beesharp.Cli` | `beesharp` CLI (`run`, `runs`, `agent`). Every command/option must be documented in `docs/cli.md` (`CliDocumentationTests`). |
| `src/Beesharp.Host` / `src/Beesharp` | ASP.NET host wiring only. Put endpoints in `Api/*Endpoints.cs` by area, never inline in `Program.cs`. |
| `tests/Beesharp.<X>.Tests` | One test project per source project (`Beesharp.Tracing.E2E.Tests` runs Aspire in-process, no Docker). |

## Key invariants
- **Warnings are errors** everywhere (`Directory.Build.props`, brain 0055). Keep `dotnet test` green.
- **Scenarios:** register with `AddScenario<T>()` in both client and server `Program.cs`. Parameter editors are generated from `ParameterSpec`, never hand-written per scenario.
- **Trimming & cache:** Release publish trims; test published output when changing reflection/serialization. If you add a stylesheet or icon to `index.html`, add it to the `?v=` sed in `.github/workflows/ci.yml`.
- **Releasing:** push `main` and the `vX.Y.Z` tag in one command (`git push origin main vX.Y.Z`).

## Build, test & local dev
```bash
dotnet test
dotnet run --project src/Beesharp          # server + client
dotnet run --project src/Beesharp.Client   # client alone (fake data)
```

### Local dev with Aspire (Aspire Dashboard + `shop-api` + `payment-api` + `beesharp`, no Docker)
AppHost: `examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj` (Aspire Dashboard `:18888`, `shop-api` `:5292`, `payment-api` `:5293`, `beesharp` `https://localhost:7050`).

1. **Check if already running** (ignore `Beesharp.Tracing.E2E.AppHost.csproj`):
   ```bash
   aspire ps --non-interactive
   ```
2. **If not running**, start in the background and wait for `beesharp`:
   ```bash
   aspire start --apphost examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj --non-interactive
   aspire wait beesharp --apphost examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj --non-interactive
   ```
3. **If already running, reuse it** — never start a second AppHost. After code edits, stop only `beesharp` (releases DuckDB/DLL locks), rebuild, and start it again:
   ```bash
   aspire resource beesharp stop --apphost examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj --non-interactive
   dotnet build examples/tracing/beesharp-host/Beesharp.Tracing.Host.csproj
   aspire resource beesharp start --apphost examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj --non-interactive
   aspire wait beesharp --apphost examples/tracing/AppHost/Beesharp.Tracing.AppHost.csproj --non-interactive
   ```
4. Use `aspire describe` / `aspire logs beesharp` with `--apphost ... --non-interactive`. Leave the shared dev AppHost running unless asked to stop it (`aspire stop`).

## UX & screenshots
- **Interactive UX:** every counter, chart element, or status must be clickable to inspect, filter, or drill down; no read-only views (brain 0006, 0029). Colour means status only (red = failed, amber = slow).
- **Verify UI changes:** run with `ASPNETCORE_ENVIRONMENT=Development`, exercise a real run with Playwright, and show the user a screenshot. Run `tests/e2e/layout-sizes.mjs` after layout changes.
- **Repo screenshots (`docs/screenshots/`):** never overwrite existing files; put new sets in a dated subfolder with a `README.md` gallery. In PR descriptions, use commit-pinned raw URLs (`raw.githubusercontent.com/<owner>/<repo>/<sha7>/...`, ≤ 150 chars) and a bare gallery URL.
