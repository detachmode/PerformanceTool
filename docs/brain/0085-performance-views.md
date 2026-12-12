# 0085. Performance investigation in 3D

- Status: Implemented
- Date: 2026-12-12

## What
The 3D page extends [0062](0062-3d-views-page.md). PerformanceAnalysis builds two projections from existing run records and call summaries. The Canvas renderer owns the camera and time range via views-3d-controls.js. Selection and navigation stay in Views3DPage.

## Why
Comparing different metrics requires different units. Bottlenecks scales each row to its own peak and gives exact values in the inspector. Concurrency is the sum of in-flight seconds divided by interval length. The other rows use completions, with nearest-rank p95 of bee durations. The possible bottleneck hint compares consecutive windows with at least 20 completions each. It flags concurrency growth of at least 10% and p95 growth of at least 20% if throughput grows at most 5%. Among matches it shows the largest absolute p95 increase.

Regressions uses up to six completed runs from the recent list and pages shared endpoints in groups of twelve. The earliest displayed run is the initial reference. Height is absolute percentage change. Color shows direction with a neutral band of ±5%. A missing measurement or zero baseline has no comparable percentage.

## Consequences
The inspector shows plan names, sample sizes and times so users can check whether workloads are comparable. The pressure hint and coincident errors are investigation leads. Neither establishes causality. Playback reveals aggregate time buckets. Freezing the chart leaves the load test running. No new storage or API is required.
