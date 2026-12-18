# 0101. Share a run and its selected details

- Status: Implemented
- Date: 2026-12-18

## What
The header's Copy link button creates an absolute URL under the app's base path.
`RunLink` and `RunLinkPage` translate between these public paths and the existing
pages with a `run` query parameter. Numbers start at one.

| Link | Opens |
|---|---|
| `/runs/{id}` | Run overview |
| `/runs/{id}/scenario/2?show=failed` | Failed bees in the second scenario entry |
| `/runs/{id}/scenario/2/bee/42?beeTab=calls` | B42 and its Calls tab |
| `/runs/{id}/calls?scenario=2` | Calls for the second entry |
| `/runs/{id}/logs?level=error` | Error logs |
| `/runs/{id}/environment` | Runtime data |
| `/runs/{id}/traces` | Saved traces |
| `/runs/{id}/traces/{traceId}?branch={branchId}&span={spanId}` | Focused branch and pinned span |

## Why
A recipient can have a different run selected. Reusing the existing page
addresses keeps filter parsing, phone tabs and browser history in one place.
Calls and Traces already read individual runs. The run layout waits for the
requested snapshot before rendering its child pages. It only uses reads so
opening a shared link cannot load history for everyone on the server.

## Consequences
The browser shows the existing page address after opening a link. Copy link
captures the current run and URL filters, plus the selected trace, trace search,
outcome and pinned span. A saved simulation preference survives opening a run
link. Links require access to the same host and retained data. Transient hover,
scroll and zoom positions are local.
