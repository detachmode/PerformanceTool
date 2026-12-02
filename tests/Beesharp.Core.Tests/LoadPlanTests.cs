using System.Text.Json;
using Beesharp.Services;
using Beesharp.Services.Scenarios;
using Beesharp.Services.Scenarios.BuiltIn;

namespace Beesharp.Core.Tests;

public class LoadPlanTests
{
    private static readonly ScenarioCatalog Catalog = new(
        [new HttpGetScenario(), new HttpPostJsonScenario(), new CustomRequestScenario(), new UserJourneyScenario()]);

    // Shape of a preset saved before parameters were typed (all values were strings).
    private const string LegacyPresetPlan = """
    {
      "scenarios": [
        { "scenarioId": "http-custom", "label": "Flaky API", "ratePerMinute": 180,
          "parameters": { "method": "GET", "url": "http://localhost:8099/flaky", "headers": "Accept: */*", "contentType": "application/json", "body": "" } },
        { "scenarioId": "user-journey", "label": "User journey", "ratePerMinute": 120,
          "parameters": { "urls": "http://localhost:8099/fast\nhttp://localhost:8099/slow" } }
      ],
      "durationSeconds": 8, "maxConcurrency": 50, "timeoutSeconds": 30
    }
    """;

    [Fact]
    public void Legacy_presets_load_and_validate_after_normalising()
    {
        var plan = JsonSerializer.Deserialize<LoadPlan>(LegacyPresetPlan, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var problems = new List<string>();
        foreach (var entry in plan.Scenarios) entry.Normalize(Catalog.Find(entry.ScenarioId)!, problems);

        Assert.Empty(problems);
        Assert.Empty(plan.Validate(Catalog));
        Assert.Equal("*/*", plan.Scenarios[0].Parameters["headers"]!["Accept"]!.GetValue<string>());
        Assert.Equal(2, plan.Scenarios[1].Parameters["urls"]!.AsArray().Count);
    }

    [Fact]
    public void Validation_reports_scenario_label_and_field()
    {
        var plan = new LoadPlan { Scenarios = [ScenarioRunConfig.CreateFor(Catalog.Find("http-get")!)] };
        plan.Scenarios[0].Parameters["url"] = "ftp://nope";
        plan.Scenarios[0].RatePerMinute = 0;
        var errors = plan.Validate(Catalog);
        Assert.Contains(errors, e => e.StartsWith("HTTP GET:") && e.Contains("http(s) URL"));
        Assert.Contains(errors, e => e.Contains("bees per minute"));
    }

    [Fact]
    public void Clone_is_deep()
    {
        var plan = new LoadPlan { Scenarios = [ScenarioRunConfig.CreateFor(Catalog.Find("http-get")!)] };
        var copy = plan.Clone();
        copy.Scenarios[0].Parameters["url"] = "https://changed.test";
        Assert.Equal("https://example.com", plan.Scenarios[0].Parameters["url"]!.GetValue<string>());
    }

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public void Old_preset_without_pattern_loads_as_linear()
    {
        var plan = JsonSerializer.Deserialize<LoadPlan>(LegacyPresetPlan, WebJson)!;
        Assert.All(plan.Scenarios, s => Assert.Equal(SpawningPattern.Linear, s.Pattern));
        Assert.All(plan.Scenarios, s => Assert.Equal(s.RatePerMinute, s.EffectiveRatePerMinute()));
    }

    [Fact]
    public void Bursts_round_trip_and_effective_rate()
    {
        var entry = ScenarioRunConfig.CreateFor(Catalog.Find("http-get")!);
        entry.Pattern = SpawningPattern.Bursts;
        entry.BeesPerBurst = 10;
        entry.BurstsPerMinute = 4;
        var json = JsonSerializer.Serialize(new LoadPlan { Scenarios = [entry] }, WebJson);
        Assert.Contains("\"Bursts\"", json);
        var back = JsonSerializer.Deserialize<LoadPlan>(json, WebJson)!.Scenarios[0];
        Assert.Equal(SpawningPattern.Bursts, back.Pattern);
        Assert.Equal(10, back.BeesPerBurst);
        Assert.Equal(4, back.BurstsPerMinute);
        Assert.Equal(40, back.EffectiveRatePerMinute());
        Assert.Equal(40, back.Clone().EffectiveRatePerMinute());
    }

    [Fact]
    public void Burst_validation()
    {
        var entry = ScenarioRunConfig.CreateFor(Catalog.Find("http-get")!);
        entry.Pattern = SpawningPattern.Bursts;
        var plan = new LoadPlan { Scenarios = [entry] };
        Assert.Empty(plan.Validate(Catalog));
        entry.BeesPerBurst = 0;
        Assert.Contains(plan.Validate(Catalog), e => e.Contains("bees per burst"));
        entry.BeesPerBurst = 1000;
        entry.BurstsPerMinute = 100;
        Assert.Contains(plan.Validate(Catalog), e => e.Contains("must not exceed"));
        entry.BeesPerBurst = 5;
        entry.BurstsPerMinute = 0;
        Assert.Contains(plan.Validate(Catalog), e => e.Contains("bursts per minute"));
    }

    [Fact]
    public void SlowThreshold_cascade_and_validation()
    {
        var entry = ScenarioRunConfig.CreateFor(Catalog.Find("http-get")!);
        var plan = new LoadPlan { Scenarios = [entry] };

        // 1. Nothing configured -> automatic (null)
        Assert.Null(plan.EffectiveThresholdsFor(entry, CallThresholds.None).ResolveMs("GET /items"));

        // 2. Plan setting applies when scenario/code have none
        plan.SlowThresholdMs = 500;
        Assert.Equal(500, plan.EffectiveThresholdsFor(entry, CallThresholds.None).ResolveMs("GET /items"));

        // 3. Scenario code default overrides plan setting
        var codeThresholds = CallThresholds.None
            .WithDefault(TimeSpan.FromMilliseconds(350))
            .For("POST /pay", TimeSpan.FromMilliseconds(1200));
        Assert.Equal(350, plan.EffectiveThresholdsFor(entry, codeThresholds).ResolveMs("GET /items"));
        Assert.Equal(1200, plan.EffectiveThresholdsFor(entry, codeThresholds).ResolveMs("POST /pay"));

        // 4. Scenario UI setting overrides both code default and plan setting, while preserving per-endpoint code rules
        entry.SlowThresholdMs = 250;
        var effective = plan.EffectiveThresholdsFor(entry, codeThresholds);
        Assert.Equal(250, effective.ResolveMs("GET /items"));
        Assert.Equal(1200, effective.ResolveMs("POST /pay"));

        // Clone & JSON round-trip preserve both levels
        var cloned = plan.Clone();
        Assert.Equal(500, cloned.SlowThresholdMs);
        Assert.Equal(250, cloned.Scenarios[0].SlowThresholdMs);
        var roundTrip = JsonSerializer.Deserialize<LoadPlan>(JsonSerializer.Serialize(plan, WebJson), WebJson)!;
        Assert.Equal(500, roundTrip.SlowThresholdMs);
        Assert.Equal(250, roundTrip.Scenarios[0].SlowThresholdMs);

        // Validation rejects non-positive or oversized values
        Assert.Empty(plan.Validate(Catalog));
        plan.SlowThresholdMs = 0;
        Assert.Contains(plan.Validate(Catalog), e => e.Contains("Slow threshold"));
        plan.SlowThresholdMs = 500;
        entry.SlowThresholdMs = LoadPlan.MaxSlowThresholdMs + 1;
        Assert.Contains(plan.Validate(Catalog), e => e.Contains("slow threshold"));
    }

    [Fact]
    public void CallTypicals_refreshes_median_during_warmup()
    {
        var typicals = new CallTypicals();
        // First sample is unusually fast (20 ms), followed by normal 100 ms samples.
        typicals.Add("GET /products/{id}", 20);
        for (var i = 0; i < 4; i++)
            typicals.Add("GET /products/{id}", 100);

        // At MinSamples (5), median must reflect the actual samples (100 ms), not freeze on sample #1 (20 ms).
        Assert.Equal(100, typicals.Typical("GET /products/{id}"));
    }
}
