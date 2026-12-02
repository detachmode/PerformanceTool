namespace Beesharp.Services;

/// <summary>
/// Shared user-facing descriptions for plan and scenario settings, rendered both in UI info tooltips
/// and in <c>beesharp run --help</c> so the UI and CLI stay in sync.
/// </summary>
public static class PlanSettingHelp
{
    /// <summary>Help text for <see cref="LoadPlan.SlowThresholdMs"/>.</summary>
    public const string SlowThresholdPlan =
        "Plan-wide slow threshold in ms applied per individual call (not to total step or bee duration). " +
        "Cascade: per-call / per-endpoint rules in code > scenario setting > scenario code default > plan setting > automatic (2x typical).";

    /// <summary>Help text for <see cref="ScenarioRunConfig.SlowThresholdMs"/>.</summary>
    public const string SlowThresholdScenario =
        "Overrides the plan slow-call threshold and scenario code default for calls in this scenario (applies per call, not to total step or bee duration). " +
        "Per-call and per-endpoint rules in code still take precedence. Leave off to inherit.";

    /// <summary>Help text for <see cref="LoadPlan.MaxConcurrency"/>.</summary>
    public const string MaxInFlightPlan =
        "Caps how many bees may run concurrently across the plan (0 = unlimited). " +
        "When the cap is reached, new arrivals are dropped instead of queuing.";

    /// <summary>Help text for <see cref="ScenarioRunConfig.MaxInFlight"/>.</summary>
    public const string MaxInFlightScenario =
        "Caps concurrent bees in flight for this scenario alone, overriding the plan cap. " +
        "Leave off to inherit the plan limit.";

    /// <summary>Help text for <see cref="ScenarioRunConfig.Pattern"/>.</summary>
    public const string SpawningPattern =
        "Linear spreads bees evenly at a steady rate per minute. " +
        "Bursts starts a group of bees together at regular intervals to test traffic spikes.";

    /// <summary>Help text for <see cref="LoadPlan.PreflightScriptId"/>.</summary>
    public const string Preflight =
        "Runs once before any scenario starts to seed data, authenticate, or populate the shared run bag. " +
        "If preflight fails, scenarios do not start.";

    /// <summary>Help text for <see cref="LoadPlan.ShutdownScriptId"/>.</summary>
    public const string Shutdown =
        "Always runs at the end of a run (after normal completion, Stop, or a failed preflight) " +
        "to clean up test data or inspect the run bag.";
}
