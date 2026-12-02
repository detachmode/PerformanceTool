# 0078. Cascading slowness thresholds (plan → scenario → call in code)

**Status:** Accepted, implemented  
**Date:** 2026-11-29  
**Related:** [0041](0041-graded-slow-colour.md), [0060](0060-calls-analysis-and-auto-http-tracking.md), [0067](0067-calls-p50-p95-overview-chart.md)

## Context
Previously, slow-call thresholds could only be configured in scenario code (`CallThresholds` / `.SlowAbove(...)`); otherwise every call fell back to the automatic `2× typical` rule. Users editing a load plan in the UI had no way to set a plan-wide or per-scenario slowness budget without modifying scenario code.

Additionally, `CallTypicals.Add` only refreshed its median on sample #1 and every 10th sample thereafter, which froze the baseline for samples #5–#10 to the single first call duration.

## Decision
1. **Three-level cascading slowness threshold** (most specific wins):
   - **Call (in code only):** `request.SlowAbove(TimeSpan)`, `ctx.CallScope(slowAbove: ...)`, `ctx.MeasureCallAsync(..., slowAbove: ...)`, and per-endpoint `scenario.SlowThresholds.For(pattern, TimeSpan)` rules.
   - **Scenario setting (UI & preset):** `ScenarioRunConfig.SlowThresholdMs` (`double?`, `null` = inherit). Overrides scenario code default and plan setting while preserving per-endpoint code rules.
   - **Scenario code default:** `scenario.SlowThresholds.Default`.
   - **Plan setting (UI & preset):** `LoadPlan.SlowThresholdMs` (`double?`, `null` = automatic).
   - **Automatic fallback:** `SlowCallRule` (`2× typical`) when none of the above are configured.
2. **Single resolution seam:** `LoadPlan.EffectiveThresholdsFor(ScenarioRunConfig entry, CallThresholds scenarioThresholds)` resolves the cascade for `LoadRunner` and `/calls` target lines; `FakeRunSource` applies the same fallback chain (`spec → entry → plan → automatic`).
3. **Plan & Scenario UI:** Mirror the existing `Max in-flight` toggle + slider/numeric input pattern in `Overview.razor` (`Slow above` pill in the plan chips strip, toggle under `Run Limits`, and toggle under scenario schedule showing the inherited source: `Code (...)`, `Plan (...)`, or `Auto (2× typical)`).
4. **Warmup fix:** `CallTypicals.Add` refreshes the median on every sample while `Count <= 20` so early bees are judged against the true warmup median rather than sample #1.
