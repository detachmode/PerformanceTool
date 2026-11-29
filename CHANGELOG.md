# Changelog

All notable changes to Beesharp are documented here.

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
