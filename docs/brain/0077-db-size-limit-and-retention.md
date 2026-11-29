# 0077. Configurable DB max size, tiered retention, and live shedding

- Status: Accepted (user decisions: unlimited default, progressive live shedding, tiered cleanup with capped failed-bee logs in Tier 3, physical compaction on startup only); implementation details Proposed, not implemented
- Date: 2026-11-29

## What
Make the DuckDB run store's size configurable and enforce it through **tiered retention** on older runs and **progressive live shedding** if a single active run overshoots the limit.

### Configuration (`Beesharp.Storage/StorageOptions.cs`)
- `Storage:MaxSizeMb` (env `Storage__MaxSizeMb`, `long?`, default `null` / `0` = **unlimited**).
- Internal target watermark: **80%** of `MaxSizeMb` (clean down to 80% when crossing 100% to avoid thrashing on every run).
- Optional `runs.pinned` (`BOOLEAN DEFAULT FALSE`) hook so baseline runs can be excluded from automatic eviction later.

### Tiered cleanup for older runs (oldest non-active, non-pinned runs first)
Aligned with brain 0028 (**failed → slow → ok**) and without skewing `/calls` percentiles:
1. **Tier 1 — Trim `ok` bee logs:** delete `logs` where `is_failed = FALSE AND is_slow = FALSE AND entry >= 0`. Host, preflight/shutdown, slow, and failed bee logs stay intact.
2. **Tier 2 — Drop heavy optional payloads:** null out `calls.headers_json` and delete `trace_spans` and `trace_fetches`.
3. **Tier 3 — Timeline & Summary (last tier before deletion):**
   - Snapshot per-endpoint aggregates (`CallEndpointsResult`: counts, errors, p50/p95/avg/max) into `run_call_summaries(run_id, json)` (~5 KB) **before** dropping `calls`.
   - Delete `calls` and all non-failed bee `logs`; keep a **small cap of failed bee logs** (e.g. up to 200 failed bees / 5,000 lines per run, prioritizing distinct error messages first) so stack traces survive for normal runs while a 100%-failed run still shrinks by ~98%.
   - Keep `runs`, `bees`, `run_call_summaries`, `run_steps`, `run_programs`, `run_runtime`, and `run_sources`. Overview cards, `/scenario/{n}` charts & errors, `/calls` p50/p95 overview, `/environment`, and `/editor?run=...` source snapshots all keep working.
4. **Tier 4 — Delete oldest runs completely:** remove all rows for the run across all tables and GC unreferenced `source_blobs`.

Each run records a `trimmed_flags` bitmask on `runs` (`OkLogs`, `HeadersAndTraces`, `SummaryOnly`, `LiveShedding`) so the UI, REST API (`StoredRunSummary`), and CLI always tell the user what was trimmed rather than showing silent empty tabs (brain 0019).

### Single run overshooting `MaxSizeMb`
- **Active live run:** never abort the run and never delete the active run. Check usage periodically (e.g. every 30 s) in the background writer; evict older runs first. If no older runs remain and the active run still exceeds `MaxSizeMb`, engage **progressive live shedding** (flag `LiveShedding` + `Warning` in host logs under `Beesharp.Storage`):
  1. **> 100%:** stop persisting `logs` of `ok` bees (still increment `bees.log_count`; keep failed/slow bee logs and host/program logs).
  2. **> 115%:** also drop `calls.headers_json`, pause `TraceFetchSession` for the run, and stop persisting `slow` bee logs.
  3. **> 135% (hard safety ceiling, or disk-full I/O error):** stop persisting new `logs` and `calls`, keeping only tiny `bees` summary rows (or pausing DB writes with a warning) so the run completes cleanly without crashing or filling the host disk.
- **Single finished or imported run:** apply Tiers 1–3 if needed, but **never auto-delete the newest / only remaining run**; log a warning that the single run exceeds `Storage:MaxSizeMb`.

### DuckDB space reclamation (`DuckDbRunStorage`)
- In DuckDB, `DELETE` + `CHECKPOINT` frees internal blocks for reuse by future writes, but does **not** shrink the `.duckdb` file on disk (`VACUUM` only updates stats). Uncommitted writes also live in `beesharp.duckdb.wal`.
- Drive the cleanup loop off **logical used bytes** (`PRAGMA database_size` → `used_blocks * block_size` + `.wal` size) after `CHECKPOINT`, so cleanup terminates once used blocks drop below the 80% target instead of looping forever on an unchanged file size.
- Shrink the physical file on disk via **startup-only compaction** (`ATTACH` temp `.compact` file → `COPY FROM DATABASE` → row-count sanity check → `DETACH` → close → atomic replace with `.bak` fallback on Windows → reopen + `InitializeSchema()`) before any HTTP traffic or runs start, only when physical file size exceeds `MaxSizeMb` and reclaimable free space is significant (e.g. > 30%). Check free disk space first (require ≥ 1.5× surviving `used_bytes`); if tight or if the swap fails with `IOException`, reopen the untouched original file, delete `.compact`, and log a warning. On startup, also clean up leftover `.compact` or restore `.bak` if `.duckdb` is missing.
- Run logical cleanup (`DELETE` + `CHECKPOINT`) on startup (before compaction), after a run finishes (once `FlushAsync` and trace fetching settle), after `ImportRunAsync`, and periodically during long runs.

## Why
- Long-running hosts and Docker deployments need a bounded disk footprint, while local dev and CI default to unlimited (`MaxSizeMb` unset) so nothing is unexpectedly dropped.
- Dropping only `ok` rows from `calls` was rejected because `GetCallEndpointsAsync` aggregates directly over `calls`, which would skew p50/p95 and error rates. Snapshotting `run_call_summaries` before dropping `calls` keeps `/calls` overview accurate at ~5 KB per run.
- Keeping `bees` + endpoint summary + capped failed-bee logs in Tier 3 shrinks a typical run by ~98% while preserving timelines, error breakdown, plan/source snapshots, and failure stack traces before any run has to be deleted outright.
- Live shedding avoids aborting a long soak test or losing the in-flight run just because a single run produced more logs than expected.

## Consequences
- Schema v8 adds `trimmed_flags INTEGER NOT NULL DEFAULT 0` (and optional `pinned BOOLEAN NOT NULL DEFAULT FALSE`) on `runs`, plus `run_call_summaries(run_id VARCHAR PRIMARY KEY, json VARCHAR NOT NULL)`. Older databases upgrade in place via `ALTER TABLE ... ADD COLUMN IF NOT EXISTS` and `CREATE TABLE IF NOT EXISTS`.
- `IRunStorage` gains `DeleteRunAsync` (useful for manual cleanup and UI/CLI too) and `GetCallEndpointsAsync` falls back to `run_call_summaries` when `calls` were trimmed.
- Idle physical compaction momentarily requires free disk space roughly equal to the surviving (post-cleanup) database size; if disk space is insufficient, skip compaction and log a warning while relying on DuckDB's internal free-block reuse.
