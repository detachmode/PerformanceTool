# 0082. Canvas Dock for the scenario timeline

Implemented on 2026-12-12. Supersedes the scenario chart rendering and interaction
rules in 0023, 0031, 0040, 0080 and 0081. Other charts keep their existing layout.

The HTML demo felt smoother because the plot, overview and track all read the
same local time window. Rebuilding a grid of HTML bars during a gesture could
move the selection and change the layout when the user lifted their finger.

Use the demo's canvas renderer, cosine lens, pointer capture, pinch anchor and
edge acceleration. Only the settled range goes back to Blazor for the bee list
and statistics. The client sends completed bees incrementally and replaces the
in-flight snapshot. Keep the scene stable during a drag. Use sequence numbers
for application selections and local time order for navigation.

Tap to pin, then Open for bee details. Inspect expands a group in place and
filters the list by its exact sequences. Back restores the parent viewport.
The slider supports keyboard navigation and exposes the preview as text.
Shift-drag still selects a time range on desktop.

Run the standalone Playwright regression with node tests/e2e/dock-scrub.mjs.
