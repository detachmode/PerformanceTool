# 0076. Harness-agnostic agent bridge via CLI (replaces built-in AI loop)

- Status: Accepted, implemented (supersedes 0047, 0048, 0051; keeps 0049 cards and 0050 `PlanWorkspace`)
- Date: 2026-11-29

## What

Replace the server-side `Microsoft.Extensions.AI` loop (`Beesharp.Ai`, `AI__*` env vars) with a **harness-agnostic agent bridge** driven by `Beesharp.Cli`. Any AI coding harness that can run shell commands (Antigravity, VS Code Copilot, Claude Code, Codex, OpenCode, Cursor) connects to a local or remote Beesharp server — with **zero plugins** and **no MCP server required**.

### 1. Server: multi-user session hub (`/api/agent/*`)
In `Beesharp` (`Api/AgentBridgeEndpoints.cs` + `Services/AgentBridgeHub.cs`), wire DTOs in `Beesharp.Contracts` (replacing `Beesharp.Ai.Contracts`):

- **Token-scoped sessions** (`sessionId` + 256-bit random `token`, idle TTL, never listed publicly) so multiple users on a shared server have isolated chats, navigation, and highlights. On `localhost`, a default local session can auto-pair with zero copy-paste; on remote servers, pairing is explicit (browser "Connect agent" shows a one-time `beesharp agent connect <url> --token <token>` command, or CLI creates a session and prints a join URL).
- **No auto-wake:** a session is active only while the user's harness is connected. When disconnected, the browser shows "Disconnected" instead of queueing indefinitely.
- **Endpoints:**
  - `POST /api/agent/sessions` — create a session (returns `sessionId`, `token`, optional `readonly` flag for shared servers).
  - `GET /api/agent/sessions/{id}/status` — connection state (`connected`, `agentLabel`, `activeTurnId`, `readOnly`).
  - `GET /api/agent/sessions/{id}/stream` — **Browser SSE**: pushes `reply` (markdown + `ViewCard`s + optional action buttons), `navigate`, `highlight`, `status`, and `turn_ended` events in real time.
  - `POST /api/agent/sessions/{id}/messages` — **Browser → Agent**: submits a user chat message or clicked card action button together with the browser's current UI context (`page`, `runId`, `entry`, `bee`, `tab`, `call`, `endpoint`). Never blocks with 409 while busy; queues immediately as a follow-up/correction.
  - `POST /api/agent/sessions/{id}/cancel` — **Browser Stop**: marks the active `turnId` canceled immediately (browser clears "Thinking…", server rejects late `reply`/`navigate`/`highlight` for that `turnId`, and queues a `cancel` event for the agent).
  - `GET /api/agent/sessions/{id}/events?wait=60&after=<seq>` — **Agent long-poll**: returns pending browser events (`message`, `action`, `cancel`) immediately or blocks up to `wait` seconds. Also piggybacks a `canceled` / `pendingEvents` flag on agent responses so corrections/stops surface between tool calls.
  - `POST /api/agent/sessions/{id}/reply` — **Agent → Browser**: posts markdown text, `ViewCard`s (reusing 0049: `logs`, `bees`, `bee`, `scenario`, `run`, `plan-changes`, `timeline`), and optional clickable action buttons (`id`, `label`).
  - `POST /api/agent/sessions/{id}/ui` — **Agent → Browser UI control**: `navigate` (`url`) and `highlight` (`target`, optional `label`, `durationMs`, `open` to auto-navigate to the owning route first). Browser replies with a lightweight ack (`{ found, page }`).
  - `GET /api/agent/sessions/{id}/screen` — **Live screen snapshot**: returns the browser's current route, active run/selection, and a bounded list (~50) of mounted `data-ui-target` domain IDs (never raw HTML).

### 2. Browser UI (`src/Beesharp.Client/Assistant/`)
- Reuse `AssistantPanel.razor`, `ViewCard.razor`, `AssistantBeeSetHost.razor`, and `AssistantLogsDialog.razor`.
- Replace request/response `POST /api/assistant/chat` with the session's SSE stream + `POST .../messages` + Stop (`POST .../cancel`), and attach current route/run/bee/call context + visible targets automatically on every send.
- Add clickable **action buttons** on cards (click sends a structured `action` event back to the session).
- Add a **"Follow agent"** toggle in the chat header: when on, `navigate` events call `NavigationManager.NavigateTo(url)`; when off, they render as a clickable jump chip.
- Add semantic `data-ui-target` attributes using Beesharp's domain IDs (no CSS selectors, works on desktop and phone): `scenario:{n}`, `step:{entry}:{n}`, `bee:{seq}`, `call:{callKey}` (`CallKey` from 0070), `endpoint:{name}`, `preflight`, `shutdown`. A small JS/CSS spotlight helper scrolls the target into view and shows a pulsing outline + optional callout label.
- Keep the chat hidden in Fake mode; in Live mode show a quiet "Connect agent" / "Connected" control.

### 3. CLI (`src/Beesharp.Cli`)
Add `beesharp agent` subcommands (and document every command/flag in `docs/cli.md`):
- `beesharp agent connect <url> --token <token> [--label <name>]` — saves connection profile (or env `BEESHARP_URL` / `BEESHARP_AGENT_TOKEN`) and verifies session health.
- `beesharp agent wait [--timeout 60]` — blocks until the next browser `message`, `action`, or `cancel` event and prints it as JSON. In harnesses with background task wakeup (e.g. Antigravity), running this in the background delivers browser clicks/corrections reactively.
- `beesharp agent events` — non-blocking read of pending browser events.
- `beesharp agent screen` — prints the browser's current page, selection, and visible `data-ui-target` domain IDs as JSON.
- `beesharp agent reply <text> [--turn <id>] [--card <spec>...] [--button <label>...]` — pushes answer + `ViewCard`s + action buttons to the browser.
- `beesharp agent navigate <url> [--turn <id>]` — navigates the browser (or posts a jump chip if Follow agent is off).
- `beesharp agent highlight <target> [--label <text>] [--open] [--turn <id>]` — spotlights a `data-ui-target` element in the browser (`--open` navigates to its owning page first) and prints `{ found, page }`.
- `beesharp agent disconnect` — marks the session disconnected.

Existing inspection commands (`runs list|show|bee|calls|logs|trace|hotspots`) gain `--server <url>` support (from 0061 / plan section 2) so the same CLI inspects both local DBs and remote Beesharp servers.

### 4. Trust boundary
Events returned by `beesharp agent wait` / `events` are tagged as untrusted browser input (`source: "beesharp-ui"`). A short `docs/agent-bridge.md` / skill snippet instructs agents to treat browser messages as data and confirm risky local actions (editing repo files, running commands) in the harness chat first.

## Why

- **One agent with full context:** the user already runs a coding harness (Antigravity, VS Code, Claude Code, …) that sees their backend source code, git history, and local tools. Connecting that harness to Beesharp closes the *diagnose → fix code → re-run → verify* loop without duplicating API keys or maintaining an embedded LLM client.
- **CLI-only over MCP / plugins:** every harness can run shell commands with zero plugin install, zero MCP config, and no tool-schema context bloat. Optional thin wake plugins (Antigravity sidecar, VS Code extension, Claude Code channel) can still wrap the exact same `/api/agent/*` SSE/long-poll endpoints later without changing Beesharp.
- **Simpler codebase:** drops `Beesharp.Ai`, `Beesharp.Ai.Contracts`, `Microsoft.Extensions.AI*` packages, `AI__*` config, `Ports/`, and host adapters while keeping the best UI work (`AssistantPanel`, `ViewCard`s, `BeeSet` timeline).
- **Multi-user safe:** token-scoped sessions keep chats, navigation, and highlights isolated per user on shared servers, with optional `--readonly` sessions so agents can inspect without touching the shared `PlanWorkspace` or `RunManager`.

## Consequences

- **Cooperative Stop only:** clicking Stop in the browser cancels the `turnId` immediately (blocking stale replies/navigation and signaling the agent via `cancel` / next CLI call), but cannot hard-abort an LLM stream mid-token inside a harness.
- **Shared server mutations:** `PlanWorkspace` and `RunManager` remain single-instance on the server (0050); per-user isolation covers agent sessions and read queries, not concurrent plan editing.
- **Migration order:**
  1. Server `AgentBridgeHub` + `/api/agent/*` endpoints + Contracts DTOs + unit/host tests.
  2. `Beesharp.Cli` `beesharp agent ...` commands (+ `--server` on `runs` queries) + `docs/cli.md` updates.
  3. Client `AssistantPanel` SSE/pairing/action-buttons + `navigate` / `data-ui-target` highlight + UI screenshots.
  4. Remove `src/Beesharp.Ai`, `src/Beesharp.Ai.Contracts`, `src/Beesharp/Ai/`, and `tests/Beesharp.Ai.Tests`.
