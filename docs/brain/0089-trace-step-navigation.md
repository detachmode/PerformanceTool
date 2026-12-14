# 0089. Finding slow work in a bee trace

- Status: Accepted
- Date: 2026-12-14

## What
Refine 0086. TraceTree gives bee and step spans neutral bars based on their own Beesharp attributes. Errors still take priority. Calls and downstream spans keep their existing self-time thresholds. Ancestors show the worst descendant alert.

## Why
A deliberate delay can dominate a step's self time. Highlighting it obscures slow calls. Service names use a separate palette assigned across the whole bee so users can follow service boundaries while focusing branches.

## Consequences
The step picker uses each visit's span ID and the existing branch URL. It lists the steps available in the bounded trace. The slow-step shortcut skips failed steps, which the picker labels as failed. The trace page and run search accept full trace IDs within a server run. The stored list also supports partial IDs.
