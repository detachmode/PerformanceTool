# 0100. Header search and shared controls

- Status: Implemented
- Date: 2026-12-17

## What
The header accepts bee numbers, trace IDs, run names, scenario labels and page
names. A page can register a filter for runs, saved traces, logs, endpoints or
runtime keys. Choosing the filter applies the query through that page's existing
state and URL handling. Filters inside menus and dialogs stay local.

## Why
Bee numbers repeat across runs. GET `/api/runs/search?q=B18` queries the stored
bees directly, newest run first, with a limit of 30 hits. Trace prefixes require
six hexadecimal characters. Use `trace:` for ambiguous numeric prefixes.
The results identify the run by time and separate inspecting a bee from looking
up its trace. Fake mode uses the browser's current run.

## Consequences
Search suggestions are cancelable. Run name suggestions use recent run summaries.
The page retains ownership of its filter, so typing does not change the view
until the user chooses a result. The phone header expands search in place.
Native selects and custom triggers share the trace toolbar's control dimensions,
border, panel colour and chevron. Custom menus retain their scrolling, filtering
and fixed actions from 0068. Action colours retain their meanings from 0087.
