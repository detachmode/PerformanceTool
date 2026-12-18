# 0102. Scenario context in the trace browser

- Status: Implemented
- Date: 2026-12-18

## What
Show the scenario entry label and full bee duration in saved traces. Search includes the label. Keep the trace ID in the row title, search and inspector. Show self time alongside inclusive duration when space permits.

## Why
A trace can contain only part of a bee. Reading the bee and its recorded plan gives the correct duration and scenario even when the actor span is absent. Both storage providers enrich fetches on read to avoid a request per bee or a schema change.

## Consequences
The waterfall still uses the visible span range for its time axis. The preview clears the full row. When pinning details reduces the waterfall height, scroll the selected row into view below the sticky header.
