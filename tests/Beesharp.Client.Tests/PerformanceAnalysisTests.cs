using Beesharp.Client.Runs;
using Beesharp.Client.Views3D;
using Beesharp.Contracts;
using Beesharp.Services;
using Beesharp.Services.Scenarios;

namespace Beesharp.Client.Tests;

public sealed class PerformanceAnalysisTests
{
    [Fact]
    public void Windows_weight_partial_and_live_intervals_and_count_completions_once()
    {
        var store = new RunStore(1);
        var plan = new LoadPlan();
        plan.Scenarios.Add(new ScenarioRunConfig { ScenarioId = "http-get", RatePerMinute = 60 });
        store.Complete(new BeeRecord(0, 0, .5, 2000, 1, store.Errors.Intern("error"), store.Errors), new BeeDetail(0, 0, [], () => []));
        store.Complete(new BeeRecord(1, 0, 2.5, 500, 1, ErrorDictionary.None, store.Errors), new BeeDetail(1, 0, [], () => []));
        var run = new RunSnapshot(FakeRunState.Running, 3, plan, ["GET"], [new ScenarioView(2, 1, 1, 1, 1, 3)], store,
            [[new RunningBee(2, 0, 1.5, [])]]);
        var w = PerformanceAnalysis.Windows(run, 3, null);
        Assert.Equal(new double[] { .5, 1.5, 2 }, w.Select(b => b.Concurrent));
        Assert.Equal(0, w[1].Completed);
        Assert.Equal(2, w[2].Throughput);
        Assert.Equal(2000, w[2].P95);
        Assert.Equal(50, w[2].FailureRate);
        Assert.Equal(1, w[2].Slow);
        Assert.Empty(PerformanceAnalysis.Windows(run with { Elapsed = 0 }, 3, null));
    }

    [Fact]
    public void Pressure_requires_rising_concurrency_and_latency_with_flat_or_falling_throughput()
    {
        LoadWindow a = new(0, 5, 12, 24, 200, 0, 0);
        LoadWindow b = new(5, 10, 15, 23, 300, 0, 0);
        Assert.Equal(1, PerformanceAnalysis.PressureWindow([a, b]));
        Assert.Null(PerformanceAnalysis.PressureWindow([a, b with { Completed = 30 }]));
        Assert.Null(PerformanceAnalysis.PressureWindow([a, b with { Completed = 8 }]));
        Assert.Null(PerformanceAnalysis.PressureWindow([a, b with { Concurrent = 10 }]));
        Assert.Null(PerformanceAnalysis.PressureWindow([a, b with { P95 = 201 }]));
    }

    [Fact]
    public void Regression_uses_the_selected_reference_and_omits_zero_or_missing_baselines()
    {
        static EndpointRun Make(string id, double latency)
        {
            CallEndpointSummaryDto Call(string key, double ms) => new(key, null, null, 3, 0, 0, ms, ms, ms, ms, ms, null, false, []);
            return new(new StoredRunSummary(id, default, default, "Finished", 5, 3, 0, 0, null),
                new() { ["search"] = Call("search", latency), ["zero"] = Call("zero", 0), [id] = Call(id, 40) });
        }
        EndpointRun[] runs = [Make("a", 100), Make("b", 150)];
        var forward = PerformanceAnalysis.Compare(runs, 0, CallsMatrixMetric.P95, 0);
        Assert.Equal(1, forward.TimeBuckets);
        Assert.Equal(50, forward.ScaleMax);
        Assert.True(forward.Cells[1].AlertBadge);
        var reverse = PerformanceAnalysis.Compare(runs, 1, CallsMatrixMetric.P95, 0);
        Assert.Equal(100d/3, reverse.ScaleMax, 6);
        Assert.False(reverse.Cells[0].AlertBadge);
        Assert.Equal("Base", reverse.Cells[1].BadgeText);
    }
}
