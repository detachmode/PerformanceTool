<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/beesharp-logo-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="docs/assets/beesharp-logo-light.png" />
    <img alt="Beesharp" src="docs/assets/beesharp-logo-dark.png" width="320" />
  </picture>
</p>

# Beesharp

A load-testing tool with a web UI: scenarios are C# (built in or uploaded as scripts), runs are stored in DuckDB.

- **[API & Scripting Guide](docs/api-guide.md)** — define scenarios & C# 15 union step machines, name/tag HTTP calls, configure load plans & presets, embed `Beesharp.Host`, and use the REST API.
- **[OpenTelemetry Tracing & Jaeger Setup](docs/tracing.md)** — distributed tracing (one bee = one trace), `traceparent` propagation, and OTLP export to Jaeger or an OpenTelemetry Collector.
- **[CLI Reference](docs/cli.md)** — headless CI runs (`beesharp run`), offline/remote run inspection (`beesharp runs`), and connecting any AI coding harness (`beesharp agent`).
- **[Domain Language](docs/context.md)** — shared vocabulary (actors/bees, scenarios, steps, calls, bursts).
- **[Release Notes](CHANGELOG.md)** — what changed in each release.

## Run with Docker Compose

The image is published to the GitHub Container Registry for `linux/amd64` and `linux/arm64` (see `.github/workflows/ci.yml`), gated by unit/integration tests and an end-to-end smoke test on both architectures.
It runs on Linux, and on Windows and macOS through Docker Desktop.

Create a `compose.yaml`:

```yaml
services:
  beesharp:
    image: ghcr.io/detachmode/beesharp:latest
    restart: unless-stopped
    ports:
      - "5281:8080"            # UI and API: http://localhost:5281
    volumes:
      - beesharp-data:/app/data                   # stored runs (DuckDB)
      - beesharp-presets:/app/presets             # saved presets
      - beesharp-environments:/app/environments   # environments
      - beesharp-scripts:/app/scripts             # scenario, preflight and shutdown scripts
      # Optional: add a script from this repo's examples/ folder (read-only).
      - ./examples/http-health-check.cs:/app/scripts/http-health-check.cs:ro
    environment:
      # Optional: cap DuckDB disk usage with tiered retention & startup compaction (unlimited when unset).
      # Storage__MaxSizeMb: 512
      # Optional: send the actors' traces (actor, step and call spans) to an OpenTelemetry collector. Off without it.
      # Tracing__NetworkEvents: "false"  # Disable DNS, TCP, TLS and HTTP events on sampled call spans (default true)
      # Tracing__OtlpEndpoint: http://otel-collector:4318   # http/protobuf; for gRPC use :4317 and Tracing__Protocol: grpc
      # Optional: control cluster-wide trace sampling (e.g. 0.1 = 10% via parentbased_traceidratio; also works without OTLP export).
      # OTEL_TRACES_SAMPLER_ARG: "0.1"
      # Optional: keep runs in memory only (nothing written to /app/data).
      # Storage__Provider: Memory

volumes:
  beesharp-data:
  beesharp-presets:
  beesharp-environments:
  beesharp-scripts:
```

Then:

```sh
docker compose up -d
docker compose logs -f beesharp
```

Open http://localhost:5281.

### Notes

- **Port:** the container listens on plain http on port `8080`. Put TLS on a reverse proxy in front of it
  (Caddy, Traefik, nginx, cloudflared); the app honours `X-Forwarded-For` and `X-Forwarded-Proto`.
- **Volumes:** named volumes start with the files that ship in the image (built-in example scripts, presets,
  an environment) and keep what you add in the UI across updates. Mounting a host folder over `/app/scripts`
  instead hides the shipped scripts, including the `preflight/` and `shutdown/` subfolders.
- **Own scripts:** mount single `.cs` files into `/app/scripts/` as shown above, or upload them in the editor.
  Scripts are compiled when the container starts.
- **Settings:** every key of `src/Beesharp/appsettings.json` can be set as an environment variable, with `__`
  between sections, e.g. `Storage__DuckDbPath: data/runs.duckdb`.
- **Update:** `docker compose pull && docker compose up -d`. Pin a version (`:1.2.3`) instead of `latest` to
  update on your own schedule.

## Storage & DB size limit

By default DuckDB storage (`data/beesharp.duckdb`) is **unlimited**. On long-running servers, Docker, or Kubernetes deployments, set a size cap in megabytes via `appsettings.json` or an environment variable:

```json
{
  "Storage": {
    "Provider": "DuckDb",
    "DuckDbPath": "data/beesharp.duckdb",
    "MaxSizeMb": 512
  }
}
```

```bash
Storage__MaxSizeMb=512
```

When `MaxSizeMb` is unset or `<= 0`, no automatic trimming runs. The limit applies to DuckDB's used blocks plus the write-ahead log. Before trimming, Beesharp checkpoints the database and measures again. Free blocks can be reused, so the file on disk may remain larger than the configured limit. Allow extra space on the volume for writes and startup compaction.

When usage exceeds the limit, Beesharp targets **80%** of the limit using a **4-tier retention policy** on oldest non-active runs first (preserving failures and summaries longest).

1. **Tier 1 (`OkLogs`):** removes logs of successful (`ok`) bees; keeps failed, slow, host, preflight, and shutdown logs.
2. **Tier 2 (`HeadersAndTraces`):** drops captured HTTP headers (`calls.headers_json`) and fetched distributed trace spans.
3. **Tier 3 (`SummaryOnly`):** snapshots per-endpoint p50/p95/error aggregates into `run_call_summaries`, then drops raw `calls` and excess logs (keeping capped failed-bee logs, charts, `/calls` overview, and source snapshots).
4. **Tier 4:** deletes the oldest runs completely and cleans up unreferenced source blobs.

If a **single active run** exceeds `MaxSizeMb` with no older runs left, Beesharp never aborts the run — it engages **progressive live shedding** (`> 100%` skips `ok` bee logs, `> 115%` also skips headers/traces/slow bee logs, `> 135%` keeps only bee summary rows). On **startup**, if the physical `.duckdb` file is over `MaxSizeMb` with significant reclaimable space, Beesharp automatically compacts it in place before serving traffic. Runs that were trimmed report their flags in the UI, REST API, and CLI.

## Command-line tool (`beesharp`)

Install `Beesharp.Cli` as a global .NET tool (requires the .NET 11 SDK/runtime):

```bash
dotnet tool install --global Beesharp.Cli
```

Update an existing installation:

```bash
dotnet tool update --global Beesharp.Cli
```

Once installed, the command is `beesharp`:

```bash
# Run a preset headlessly (e.g. in CI)
beesharp run --preset "Black Friday" --env Staging --root ./load-tests --export run.zip

# Inspect an exported run bundle offline or query a live server
beesharp runs summary run.zip
beesharp runs list --url http://localhost:5281

# Connect any AI coding harness (Antigravity, VS Code, Claude Code, Codex, ...) to your live browser session
beesharp agent connect http://localhost:5281 --label Antigravity
beesharp agent wait
```

See [docs/cli.md](docs/cli.md) for all subcommands, options, exit codes, and local build instructions.

## Examples

Upload [Catalog browse](examples/catalog-browse.cs) in **Scripts** and select **Try** to simulate a shopping session without an external API.
Add it to a plan to explore grouped settings, duration presets and the in-flight limit.
The [scripting guide](docs/api-guide.md) explains how to customize the parameter editor and plan cards.

`examples/` holds standalone .NET 11 file-based scenario scripts (`#:package Beesharp.Core@0.1.0`) and a full Aspire-style host project:

- `http-health-check.cs`: fetches one URL per run and fails on an error status or a slow answer. A plain scenario without steps.
- `checkout-steps.cs`: C# 15 `union` step-machine scenario (`Log in → Search → Open product → Add to cart → Pay`) with dynamic repeats, retries, and simulated calls.
- `host-app/HostExample.csproj`: Aspire-style `Beesharp.Host` project with embedded Blazor UI, plain .NET DI (`DemoTokenCache`), a compiled `Scenario<TParams, TStep>`, and a strongly typed default preset (`dotnet run --project examples/host-app` for the UI, or `dotnet run --project examples/host-app -- run --preset Smoke --duration 5` headless).
- `tracing/`: full Docker Compose distributed-tracing stack (Beesharp + OpenTelemetry Collector + Jaeger v2 / optional Elastic + two instrumented demo services `shop-api` and `payment-api`). See [`docs/tracing.md`](docs/tracing.md) and [`examples/tracing/README.md`](examples/tracing/README.md).
