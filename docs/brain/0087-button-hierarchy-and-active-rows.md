# 0087. Unified button hierarchy (bee yellow primary, emerald execute) and active row indicators

- Status: Accepted, implemented
- Date: 2026-12-13

## What

1. **Five distinct button roles** (`src/Beesharp.Client/wwwroot/app.css`):
   - **Primary (`.btn.primary`, sidebar `.workspace-start`)**: bee yellow (`--btn-primary-bg: #ffcb45`, hover `#ffda75`, dark text `#151923`) for primary creation, commit and workspace actions (`+ New run`, `+ New plan`, `Save`, `+ Add scenario`, `Done`).
   - **Run / Execute (`.btn.run`, `.btn.start`, `.run-pf-trigger`)**: emerald green (`--btn-run-bg: #059669`, hover `#10b981`, white text) reserved **strictly for starting load** (`▶ Run`, `▶ Start run`).
   - **Secondary (`.btn.secondary`)**: dark slate with a crisp border (`--btn-secondary-bg: #262b34`, border `rgba(204, 204, 220, 0.16)`, light text `#eef0f6`) for supporting actions (`Configure plan`, `Watch live run`, `Edit`).
   - **Tertiary / Ghost (`.btn.tertiary`, `.btn.ghost`)**: subtle translucent dark (`rgba(255, 255, 255, 0.04)` with `var(--border)`) for utility actions (`Load preset`, `Reload preset`, `Cancel`, `Logs`).
   - **Danger / Stop (`.btn.danger`, `.btn.stop`)**: coral red tint (`--btn-danger-bg`) for destructive and stop actions.
2. **No duplicate `+ New run` on desktop**: the Runs header hides `.home-new-run` when the desktop sidebar rail is visible, keeping it visible on phone/drawer layouts.
3. **Inset rounded active-row indicator (calm blue, no pink/purple)**: `--inspect` is calm blue (`#60a5fa`, replacing lilac `#c4b8ff`) across active rows, `Current` badges, plan share bars, and Dock selection. Active and selected rows (`.home-preset-row.is-active`, `.tx-row.picked`, `.tx-entry[aria-pressed=true]`, `.workspace-nav .recent-run[aria-current]`) use a soft `color-mix` tint plus a 3 px inset rounded pill bar (`::before`) instead of `box-shadow: inset 2px 0`, so indicators never clip or spike against rounded container corners.

## Why

- Using emerald green for both `+ New run`/`+ New plan` and `▶ Start run` while the sidebar `+ New run` was bee yellow created conflicting primary signals on the same screen.
- Solid white secondary buttons (`Configure plan`) were visually louder than green execution buttons on the dark UI.
- Full-height `inset` box-shadow left borders clipped awkwardly at rounded card/list corners.

## Consequences

- Supersedes the button hierarchy section of brain 0075.
- New execution buttons should use `.btn.run`; new primary create/save buttons use `.btn.primary`; supporting buttons use `.btn.secondary` or `.btn.tertiary`.
