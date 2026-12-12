# 0081. Scenario chart Dock

Implemented on 2026-12-12. Extends 0080 and updates the grouped preview in 0037.

Dragging the lower track previews a bee or group. Releasing pins the preview so
a phone user can read it without opening a different tab. Inspect and Enter
open the existing details or group list. Tapping the bars still opens details
directly. The track and bars share one time window. Holding the track near
either edge pans that window while preserving its span.

Group height shows maximum duration. Stacked colours show outcome counts even
without hover. On zoom, bursts unfold when individual bars fit. For scenarios
configured to run in bursts, allow scheduler jitter within one bucket up to
the smaller of 50 ms and a tenth of the burst interval. Linear scenarios keep
the tighter test so nearby independent requests stay grouped.
