---
name: beesharp-cli
description: >-
  Use when installing, updating, or running the `beesharp` .NET global tool (`Beesharp.Cli`)
  to run load tests headlessly, inspect live or exported runs/traces, or operate the live
  Beesharp browser agent bridge (`beesharp agent connect|wait|screen|progress|reply|navigate|highlight`).
---

# Beesharp CLI (`beesharp`) Skill

Operational guide for installing, updating, and effectively using the `beesharp` CLI (`Beesharp.Cli`), including the subtler conventions around numbering, quoting, view cards, highlighting, and trace analysis.

Full command/option reference: `docs/cli.md` (or `beesharp <command> --help`).

---

## 1. Install, Check, and Update the .NET Global Tool

The NuGet package ID is **`Beesharp.Cli`** and the installed command name is **`beesharp`** (requires the .NET 11 SDK/runtime).

```bash
# Check if installed and which version
beesharp --help
dotnet tool list --global | grep -i beesharp

# Install from NuGet
dotnet tool install --global Beesharp.Cli

# Update an existing global installation to the latest version
dotnet tool update --global Beesharp.Cli
```

### Install or update from a local checkout
```bash
dotnet pack src/Beesharp.Cli -c Release -o ./nupkg
dotnet tool update --global Beesharp.Cli --add-source ./nupkg
# (Use `install` instead of `update` the first time)
```

### Run from source without installing
Everything after `--` is forwarded to `beesharp`:
```bash
dotnet run --project src/Beesharp.Cli -- <subcommand> [options]
```

> **Tip (macOS / non-login shells):** Ensure `~/.dotnet/tools` (for global `beesharp`) and `/opt/homebrew/bin` or `/usr/local/share/dotnet` (for `dotnet`) are on `PATH` (e.g. run via `zsh -lc '...'`).

---

## 2. Live Browser Agent Bridge (`beesharp agent`)

Connect any coding harness to a live Beesharp UI session without plugins or MCP.

### Connecting & TLS gotcha
1. The user copies a command from the Beesharp Agent panel:
   ```bash
   beesharp agent connect https://localhost:7050 --session <id> --token <token>
   ```
2. **LAN HTTPS dev-cert gotcha:** If the user opened Beesharp via a LAN IP (e.g. `https://192.168.0.50:7050`) and `beesharp agent connect` fails with `The SSL connection could not be established`, the local dev cert is only valid for `localhost`. On the same machine, replace the host with `https://localhost:<port>` while keeping the same `--session` and `--token`.
3. **Auto-detected agent label:** Omit `--label` to auto-detect the harness name from environment variables (`Antigravity`, `Claude Code`, `Codex`, `Cursor`, `VS Code`), or override with `--label "<name>"` or `BEESHARP_AGENT_LABEL`.
4. Credentials and the event cursor are saved to `~/.beesharp/agent-session.json` (override with `--profile <path>`).

### The Interactive Event Loop
```bash
# 1. Block until a browser message, action button click, or cancel arrives
beesharp agent wait --json

# 2. Show live shimmer progress while investigating
beesharp agent progress "Inspecting slowest calls..."

# 3. Inspect what the user currently sees (page, runId, visible data-ui-target list)
beesharp agent screen --json

# 4. Reply with markdown, interactive view cards, and clickable follow-up buttons
beesharp agent reply "$REPLY_TEXT" \
  --turn <turnId> \
  --card "run:<runId>" \
  --button "inspect-slow=Drill into slow calls"

# 5. Immediately resume `beesharp agent wait --json` for the next event
```

### Subtle Agent Bridge Rules
- **Always pass `--turn <turnId>`** on `reply`, `navigate`, and `highlight` when answering a turn so cooperative **Stop** works cleanly.
- **Watch for mid-turn follow-ups:** If `reply` prints `Note: N newer browser event(s) are pending`, run `beesharp agent events --json` immediately so you don't miss a correction the user sent while you were working.
- **Never put unescaped backticks in double-quoted shell strings!** Zsh/bash will execute `` `...` `` as command substitution. Always use a **single-quoted heredoc** for markdown `--body` or `reply` text:
  ```bash
  BODY=$(cat << 'EOF'
  ### Root failure
  ```http
  POST http://localhost:5292/pay -> 502 Bad Gateway
  ```
  EOF
  )
  beesharp agent highlight bee:9 --label "B9 failed" --body "$BODY" --duration 15000 --turn <turnId>
  ```

---

## 3. Harder-to-Understand Conventions & Pitfalls

### 1-based vs 0-based Numbering (Critical!)
Beesharp displays 1-based numbers to humans (`B1`, scenario `1`, step `1`), while internal storage/wire DTOs use 0-based `sequence` and `entry`. Know which each surface expects:

| Surface | Numbering | Example for bee `B9` in 3rd scenario |
| --- | --- | --- |
| `beesharp runs` CLI flags (`--entry`, `--step`, `runs bee`) | **1-based** | `--entry 3`, `runs bee latest B9` (or `9`) |
| Browser URLs (`agent navigate`) | **1-based** | `/scenario/3?bee=9` |
| DOM `data-ui-target` (`agent highlight`, `agent screen`) | **1-based** | `bee:9`, `scenario:3` |
| REST API JSON (`/api/runs/...`) | **0-based** | `entry: 2`, `sequence: 8` |
| `agent reply --card` (`bee:<run>:<n>`) | **1-based** | `--card "bee:<runId>:9"` |

### `agent highlight` Targets & Page Visibility
- `highlight` can only spotlight elements **currently rendered in the DOM**.
- Always check `beesharp agent screen --json` → `targets` first, OR navigate to the owning page first:
  ```bash
  beesharp agent navigate "/scenario/3?bee=9" --run <runId> --turn <turnId>
  beesharp agent highlight bee:9 --label "B9 failed — HTTP 502" --body "$BODY" --duration 15000 --turn <turnId>
  ```
- Valid target shapes: `scenario:<n>`, `step:<entry>:<n>`, `bee:<n>`, `call:<callKey>`, `endpoint:<name>`, `preflight`, `shutdown`.
- Highlighting a selectable row (`bee:*`, `call:*`, `endpoint:*`) automatically clicks/selects it so the right-hand detail panel updates to match the popup.
- `--body` supports mini-markdown: `##`/`###` headings, `**bold**`, inline `` `code` ``, bullet lists (`- ...`), and fenced code blocks (```` ```http ```` / ```` ```log ````). Long bodies collapse with a **Show more** toggle.

### `agent reply --card` & `--button` Specs
- `--card` (repeatable):
  - `run:<runId>` — run summary card
  - `bee:<runId>:<seq0>` — single bee card (0-based sequence)
  - `bees:<runId>[:outcome]` — filtered bees (`failed`, `slow`, `ok`)
  - `calls:<runId>[:endpoint]` — endpoint/calls breakdown
  - `logs:<runId>[:query]` — log snippet card
  - `timeline:<runId>:<seq0,seq0,...>` — mini timeline comparing specific bees
- `--button` (repeatable): `id=Label` (or just `Label`). Clicking sends an event with `type: "action"` and `actionId: "<id>"`.
- `--changed <area>`: tells the UI to refresh live state (`plan`, `presets`, `environments`, `scripts`, `preflights`, `run`).

---

## 4. Inspecting Runs & Traces (`beesharp runs`)

### Offline Bundles vs Live Server
- **Offline:** Pass a `.zip` (Parquet), `.duckdb`, or `.json` export directly as `<target>`. Offline queries never touch a live DB and lazily extract only the Parquet tables needed (e.g. `summary`/`calls` skip `logs.parquet`).
- **Live server:** Pass `--url <server>` (or set `BEESHARP_URL`) and use `<runId>`, `latest`, or `prev` as `<target>`.
- Always pass `--json` when parsing output programmatically — it emits untruncated camelCase JSON to stdout.

### Recommended Triage Sequence
```bash
beesharp runs list --url http://localhost:5281 --json
beesharp runs summary latest --url http://localhost:5281 --json
beesharp runs errors latest --url http://localhost:5281 --json
beesharp runs calls latest --url http://localhost:5281 --slowest 10 --json
beesharp runs bee latest B9 --url http://localhost:5281 --json
beesharp runs logs latest --url http://localhost:5281 --bee B9 --json
```

### Distributed Traces (`hotspots` & `trace`)
- Every call records W3C `traceId` / `spanId` automatically, even without a trace store.
- `runs hotspots` and `runs trace` analyze **backend service spans** fetched into the run. They only have data if `TraceStore.Url` (e.g. Jaeger `http://localhost:16686`) was configured in the run's environment.
- Exit code `3` means the trace was not found in the run's stored traces.

### Comparing Two Runs
```bash
beesharp runs compare baseline.zip candidate.zip --json
beesharp runs compare prev latest --url http://localhost:5281 --json
```

---

## 5. Headless Load Runs (`beesharp run`)

```bash
beesharp run --preset "Shop journey" --env Local --root ./load-tests --export ./run.zip --json ./summary.json
```
- Runs preflight → scenarios → shutdown program (identical to the web UI).
- `Ctrl+C` cancels in-flight bees (reported as failed/canceled), still runs the shutdown program, and saves the run.
- **Exit codes:** `0` all bees succeeded · `1` at least one bee failed/canceled/stopped · `2` could not run (bad args, missing preset, unreachable server) · `3` trace not found.
