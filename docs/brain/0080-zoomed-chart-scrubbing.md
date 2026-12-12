# 0080. Scrubbing sparse time grids and bursts

- Status: Implemented
- Date: 2026-12-12
- Related: 0023, 0037, 0040, 0043

A three-second window can contain five bees and dozens of empty slots. Magnifying
the slot under a finger enlarged empty space and made an already unfolded burst
bar grow to half the screen.

For an isolated bar, borrow equally from the adjacent gaps up to a 32 CSS pixel
footprint. Keep the centre and the timeline span fixed. A phone burst targets
7–30 CSS pixels per member before slot rounding and hysteresis. Its label includes
the burst start when space permits, with an arrow for starts outside the window.
The Bees list still counts actual starts inside the window.

Use visible occupied widths for the zoomed lens. On an axis drag, choose the
nearest visible resting centre even in a gap. This keeps preview and release
consistent. Ordinary clicks retain the bounded hit test. A swipe across the bars
pans the time window and a double tap on a burst centres its actual start.
