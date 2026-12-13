# 0088. DuckDB retention and HTTP network events

- Status: Accepted
- Date: 2026-12-13

## What
Retire Beesharp's secondary ART indexes on startup. Keep primary keys. Recheck used blocks plus WAL after checkpoint before trimming. Commit each tier per run atomically and stop trimming if checkpoint fails. Keep startup compaction (0077).

Include network events by default on sampled HTTP call spans with tracing enabled. Set `Tracing:NetworkEvents=false` to opt out (0063, 0079). Both HTTP recording paths attach the call to the existing wire timing scope.

## Why
A reported bulk delete failed during ART maintenance. Removing secondary indexes avoids that path on high-volume tables. A transient WAL spike can otherwise cause irreversible trimming. Network milestones explain connection setup within the existing span while preserving the slow-call calculation.

## Consequences
Selective queries may scan more data. Used blocks can include partially empty blocks. The limit remains a logical target. Network listeners are process-wide while enabled. Only event names within a sampled call scope are recorded. Those scopes are never recycled because connection work can outlive a call.
