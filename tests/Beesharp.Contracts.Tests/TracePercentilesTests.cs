using Beesharp.Contracts;

namespace Beesharp.Contracts.Tests;

public class TracePercentilesTests
{
    private static TraceSpanDto Span(int n) =>
        new($"trace{n}", "span", null, "payments", "POST /charge", "server", 0, n);

    private static TraceFetchDto Fetch(int n) =>
        new($"trace{n}", n, TraceFetchStatus.Found, null, 1, 1, [], DateTimeOffset.UnixEpoch);

    private static CallFact Call(int n) =>
        new(n, n, 0, 0, 0, 0, 0, n, 200, 0, null, "POST /charge", null, "POST /charge", "POST", "shop", null,
            TraceId: $"trace{n}", SpanId: "span");

    [Fact]
    public void Percentiles_use_all_successful_calls_but_jump_only_to_the_nearest_saved_span()
    {
        var calls = Enumerable.Range(1, 100).Select(Call).Append(Call(500) with { Error = "failed" }).ToList();
        var result = TracePercentiles.Build("trace48", "span", calls, [Span(48), Span(100)], [Fetch(48), Fetch(100)])!;
        Assert.False(result.SavedSpansOnly);
        Assert.Equal(100, result.Count);
        Assert.Equal([50d, 95d, 99d], result.Points.Select(p => p.DurationMs));
        Assert.Equal([48, 100, 100], result.Points.Select(p => p.Example!.Sequence));
    }

    [Fact]
    public void Bare_client_methods_compare_only_the_same_path_and_destination()
    {
        static TraceSpanDto Post(int n, string url) => Span(n) with
        {
            Name = "POST", Kind = "client",
            Attributes = new Dictionary<string, string> { ["http.request.method"] = "POST", ["url.full"] = url }
        };
        var result = TracePercentiles.Build("trace1", "span", [],
            [Post(1, "http://localhost:5293/refund?order=1"), Post(2, "http://localhost:5293/refund"),
             Post(3, "http://localhost:5293/pay"), Post(4, "http://localhost:5294/refund")], [Fetch(1), Fetch(2)])!;
        Assert.Equal("POST /refund", result.Endpoint);
        Assert.Equal(2, result.Count);
    }

    [Fact]
    public void Downstream_comparisons_isolate_service_and_kind_and_match_route_templates()
    {
        var tags = new Dictionary<string, string> { ["http.request.method"] = "GET", ["http.route"] = "/order/{id}" };
        var first = Span(1) with { Name = "GET /order/1", Attributes = tags };
        var second = Span(2) with { Name = "GET /order/2", Attributes = tags };
        var result = TracePercentiles.Build("trace1", "span", [],
            [first, second, first with { Service = "other" }, second with { Kind = "client" }], [Fetch(1), Fetch(2)])!;
        Assert.True(result.SavedSpansOnly);
        Assert.Equal(2, result.Count);
        Assert.Equal("GET /order/{id}", result.Endpoint);
        Assert.Equal(2, result.Points.Last().Example!.Sequence);
    }

    [Fact]
    public void No_successful_example_does_not_link_to_a_failed_call()
    {
        var failed = Call(2) with { Error = "timeout" };
        var result = TracePercentiles.Build("trace2", "span", [Call(1), failed], [Span(2)], [Fetch(2)])!;
        Assert.All(result.Points, p => Assert.Null(p.Example));
        var fallback = TracePercentiles.Build("trace2", "span", [failed], [Span(2)], [Fetch(2)])!;
        Assert.True(fallback.FailuresOnly);
        Assert.Equal(2, fallback.Points[0].Example!.Sequence);
    }

    [Fact]
    public void Direct_call_percentiles_default_to_same_scenario_and_step_and_can_widen()
    {
        static CallFact CallIn(int n, int entry, int step, double ms) =>
            new(n, n, entry, step, 0, 0, 0, ms, 200, 0, null, "GET /orders/1", null, "GET /orders/{id}", "GET", "shop", null,
                TraceId: $"trace{n}", SpanId: "call");

        var calls = new[]
        {
            CallIn(1, entry: 0, step: 0, ms: 10),
            CallIn(2, entry: 0, step: 0, ms: 20),
            CallIn(3, entry: 0, step: 1, ms: 100),   // same scenario, different step
            CallIn(4, entry: 1, step: 0, ms: 500),   // different scenario
        };
        var spans = calls.Select(c => new TraceSpanDto(c.TraceId!, "call", null, "beesharp", "GET /orders/{id}", "client", 0, c.DurationMs)).ToList();
        var fetches = calls.Select(c => Fetch(c.Sequence)).ToList();

        var byStep = TracePercentiles.Build("trace1", "call", calls, spans, fetches)!;
        Assert.Equal(TraceCompareScopes.Step, byStep.Scope);
        Assert.Equal(2, byStep.Count);
        Assert.Equal(20d, byStep.Points.Last().DurationMs);

        var byScenario = TracePercentiles.Build("trace1", "call", calls, spans, fetches, TraceCompareScopes.Scenario)!;
        Assert.Equal(3, byScenario.Count);
        Assert.Equal(100d, byScenario.Points.Last().DurationMs);

        var byRun = TracePercentiles.Build("trace1", "call", calls, spans, fetches, TraceCompareScopes.Run)!;
        Assert.Equal(4, byRun.Count);
        Assert.Equal(500d, byRun.Points.Last().DurationMs);
    }

    [Fact]
    public void Downstream_span_percentiles_isolate_owning_scenario_step_and_call_path()
    {
        static CallFact OwnerCall(int n, int entry, int step, string ep) =>
            new(n, n, entry, step, 0, 0, 0, 100, 200, 0, null, ep, null, ep, "GET", "shop", null,
                TraceId: $"trace{n}", SpanId: "call");

        var calls = new[]
        {
            OwnerCall(1, entry: 0, step: 0, ep: "POST /checkout"),
            OwnerCall(2, entry: 0, step: 0, ep: "POST /checkout"),
            OwnerCall(3, entry: 0, step: 1, ep: "POST /checkout"),   // different step
            OwnerCall(4, entry: 1, step: 0, ep: "POST /checkout"),   // different scenario
            OwnerCall(5, entry: 0, step: 0, ep: "GET /catalog"),     // different parent call
        };
        var spans = new List<TraceSpanDto>
        {
            new("trace1", "svc", "call", "db", "SELECT orders", "client", 0, 12),
            new("trace2", "svc", "call", "db", "SELECT orders", "client", 0, 24),
            new("trace3", "svc", "call", "db", "SELECT orders", "client", 0, 90),
            new("trace4", "svc", "call", "db", "SELECT orders", "client", 0, 300),
            new("trace5", "svc", "call", "db", "SELECT orders", "client", 0, 400),
        };
        var fetches = calls.Select(c => Fetch(c.Sequence)).ToList();

        var byStep = TracePercentiles.Build("trace1", "svc", calls, spans, fetches)!;
        Assert.Equal(2, byStep.Count);
        Assert.Equal("POST /checkout", byStep.ParentEndpoint);
        Assert.Equal(24d, byStep.Points.Last().DurationMs);

        var byScenario = TracePercentiles.Build("trace1", "svc", calls, spans, fetches, TraceCompareScopes.Scenario)!;
        Assert.Equal(3, byScenario.Count);
        Assert.Equal(90d, byScenario.Points.Last().DurationMs);

        var byRun = TracePercentiles.Build("trace1", "svc", calls, spans, fetches, TraceCompareScopes.Run)!;
        Assert.Equal(5, byRun.Count);
        Assert.Equal(400d, byRun.Points.Last().DurationMs);
    }
}
