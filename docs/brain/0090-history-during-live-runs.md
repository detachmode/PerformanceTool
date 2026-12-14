# 0090. Inspect history during an active run

- Status: Accepted
- Date: 2026-12-14

## What
A stored snapshot stays selected while the server runs another plan. In
`IRunSource`, `IsRunning` describes the selected run and `HasActiveRun`
describes the workspace. The header and Runs page show the active run and
offer a direct route back to its overview.

## Why
A live refresh, a late control response or a remote preset change could replace
a stored result. The user needs to inspect past results without losing track
of the current run or accidentally controlling it.

## Consequences
Supersedes the history restriction in 0083. The client switches to lightweight
status polling after a snapshot loads. The active run's counters stay separate
from the selected result. Returning to live resumes detailed polling. Run
controls belong to the displayed run, and starting another run stays disabled
while the server is busy.
