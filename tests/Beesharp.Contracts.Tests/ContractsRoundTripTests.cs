using System.Text.Json;
using System.Text.Json.Nodes;
using Beesharp.Services;
using Beesharp.Services.Scenarios;

namespace Beesharp.Contracts.Tests;

/// <summary>The REST wire types in Beesharp.Contracts survive System.Text.Json with the web defaults both sides use (brain 0054).</summary>
public class ContractsRoundTripTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static T RoundTrip<T>(T value)
    {
        var json = JsonSerializer.Serialize(value, Web);
        var back = JsonSerializer.Deserialize<T>(json, Web)!;
        Assert.Equal(json, JsonSerializer.Serialize(back, Web));
        return back;
    }

    [Fact]
    public void Run_status_keeps_its_property_names_and_values()
    {
        var dto = new LiveRunStatusDto(
            "r1", "Running", 12.5, DateTimeOffset.UtcNow, new LoadPlan(),
            [new LiveScenarioViewDto(10, 8, 2, 1, 0, 0, 0, [0, 1], [1, 1])],
            [new LiveBeeDto(0, 0, 1.5, 120, 200, 42, "boom", 0, FailedStep: 1, FailedRep: 2)],
            7, 3, "DuckDb", null, PreflightState: "Done",
            RunningBees: [new LiveRunningBeeDto(8, 0, 11.9, Step: 1, Rep: 2)],
            RuntimeVersion: 4,
            Steps: [[new StepInfo("Log in"), new StepInfo("Pay")]],
            NextBeeIndex: 12);
        var json = JsonSerializer.Serialize(dto, Web);
        var node = JsonNode.Parse(json)!.AsObject();
        Assert.Equal("r1", (string?)node["runId"]);
        Assert.Equal("Running", (string?)node["state"]);
        Assert.Equal(7, (int?)node["lastSequence"]);
        Assert.NotNull(node["newBees"]);
        Assert.Equal(4, (long?)node["runtimeVersion"]);
        Assert.Equal(12, (int?)node["nextBeeIndex"]);   // the cursor of the live bee poll (afterIndex)
        var back = RoundTrip(dto);
        Assert.Equal(dto.NewBees[0], back.NewBees[0]);
        Assert.Equal(dto.RunningBees![0], back.RunningBees![0]);
        Assert.Equal(2, back.Steps![0].Count);
        Assert.Equal(1, back.NewBees[0].FailedStep);
        Assert.Equal(2, back.NewBees[0].FailedRep);
        Assert.Equal(1, back.RunningBees[0].Step);
        Assert.Equal(2, back.RunningBees[0].Rep);
    }

    [Fact]
    public void Stored_run_bee_detail_and_log_page_round_trip()
    {
        RoundTrip(new StoredRunSummary("r1", DateTimeOffset.UtcNow, null, "Finished", 3, 10, 1, 99, null));
        var trimmed = RoundTrip(new StoredRunSummary("r2", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "Finished", 5, 10, 1, 12, null, RunTrimmedFlags.OkLogs | RunTrimmedFlags.HeadersAndTraces));
        Assert.Equal(RunTrimmedFlags.OkLogs | RunTrimmedFlags.HeadersAndTraces, trimmed.TrimmedFlags);
        var detail = RoundTrip(new StoredBeeDetail("r1", 2, 0, 1, 50, 500, 10, "boom",
            [new RecordedCall("GET /x", 0, 50, 500, 10, "boom")], [new RecordedLog(0.5, "Error", "bad", "stack", null)]));
        Assert.Single(detail.Calls);
        var page = RoundTrip(new LogPageResult(1, 0, 200,
            [new StoredLogRow(1, 2, "B3", 0, 0.5, "Error", "bad", null, 0, 2, true, false)]));
        Assert.Equal("B3", page.Items[0].BeeName);
        RoundTrip(new LiveLogEntryDto(1, 2, "B3", 0, 0.5, DateTimeOffset.UtcNow, "Info", "hi", null));
    }

    [Fact]
    public void Trace_and_span_ids_round_trip_under_their_json_names()
    {
        const string trace = "4d7ce6ac47fbe9b3822d67a473ce9774";
        var detail = RoundTrip(new StoredBeeDetail("r1", 2, 0, 1, 50, 200, 10, null,
            [new RecordedCall("GET /x", 0, 50, 200, 10, TraceId: trace, SpanId: "00f067aa0ba902b7")], [], TraceId: trace));
        Assert.Equal(trace, detail.TraceId);
        Assert.Equal(("4d7ce6ac47fbe9b3822d67a473ce9774", "00f067aa0ba902b7"), (detail.Calls[0].TraceId, detail.Calls[0].SpanId));

        var node = JsonNode.Parse(JsonSerializer.Serialize(detail, Web))!.AsObject();
        Assert.Equal(trace, (string?)node["traceId"]);
        Assert.Equal("00f067aa0ba902b7", (string?)node["calls"]![0]!["spanId"]);

        var sample = RoundTrip(new CallSampleDto(1, 2, "B3", 0, 0, 0, 1, 0, 50, 200, 10, null, "GET /x", "https://x/x", "GET /x", false, 40, null, trace, "00f067aa0ba902b7"));
        Assert.Equal((trace, "00f067aa0ba902b7"), (sample.TraceId, sample.SpanId));
        var slowest = RoundTrip(new SlowestCallDto(1, 2, "B3", 0, null, 0, null, 0, 1, 50, 200, 10, null, "GET /x", null, false, null, TraceId: trace, SpanId: "00f067aa0ba902b7"));
        Assert.Equal(trace, slowest.TraceId);

        // Runs recorded before tracing have none.
        Assert.Null(RoundTrip(new StoredBeeDetail("r1", 2, 0, 1, 50, 200, 10, null, [], [])).TraceId);

        var uiCfg = RoundTrip(new TracingUiConfig("http://localhost:16686/trace/{traceId}"));
        Assert.Equal("http://localhost:16686/trace/{traceId}", uiCfg.TraceUrlTemplate);
        Assert.Null(RoundTrip(new TracingUiConfig(null)).TraceUrlTemplate);
    }

    [Fact]
    public void Log_rows_carry_their_step_and_the_facets_round_trip()
    {
        var row = RoundTrip(new StoredLogRow(1, 2, "B3", 0, 0.5, "Error", "bad", null, 0, 2, true, false, Step: 3));
        Assert.Equal(3, row.Step);
        var facets = RoundTrip(new LogFacets(7, new Dictionary<string, long> { ["Error"] = 4, ["Information"] = 3 }, [5, 2], [new LogStepCount(0, 3, 0), new LogStepCount(1, 4, 4)], Preflight: 2, Shutdown: 1));
        Assert.Equal(4, facets.Levels["Error"]);
        Assert.Equal([5L, 2L], facets.Entries);
        Assert.Equal(new LogStepCount(1, 4, 4), facets.Steps[1]);
        Assert.Equal(2, facets.Preflight);
        Assert.Equal(1, facets.Shutdown);

        var prog = RoundTrip(new StoredProgramRunDto("Succeeded", "WarmupPreflight.cs", null, ["[12:00:00] [INF] Ready"]));
        Assert.Equal("WarmupPreflight.cs", prog.Name);
        Assert.Single(prog.Logs);
    }

    [Fact]
    public void Script_plan_and_request_types_round_trip()
    {
        var summary = new ScriptScenarioSummary("s", "s.cs", "script:s", "S", "d", "code", DateTimeOffset.UtcNow, new JsonObject { ["a"] = 1 });
        var compile = RoundTrip(new ScriptCompileResult(true, summary, [new ScriptDiagnosticDto("CS1", "Error", 1, 2, "m")]));
        Assert.Equal(1, (int?)compile.Script!.Parameters["a"]);
        RoundTrip(new ScriptTestRunResult(true, "id", "n", 200, 1, 2, 3, 4, null, [new ScriptRecordedCall("GET", "u", 200, 1, 2)], ["log"]));
        RoundTrip(new PreflightCompileResult(true, new PreflightScriptSummary("p", "p.cs", "P", "c", DateTimeOffset.UtcNow, IsCompiled: true), []));
        RoundTrip(new PreflightRunResult(true, 5, null, ["x"]));
        RoundTrip(new ScenarioInfoDto("id", "n", "d", true, "s", new JsonObject { ["type"] = "object" }));
        var compiledSrc = RoundTrip(new CompiledScenarioSourceDto("http-get", "HTTP GET", "HttpGetScenario.cs", "class HttpGetScenario {}", "EmbeddedPdb", "Beesharp.Services.Scenarios.BuiltIn.HttpGetScenario", [new CompiledSourceFileDto("HttpGetScenario.cs", "class HttpGetScenario {}", "EmbeddedPdb")]));
        Assert.Equal("EmbeddedPdb", compiledSrc.Origin);
        var runSrc = RoundTrip(new RunSourceSnapshotDto("scenario", "http-get", "HTTP GET", "HttpGetScenario.cs", "class HttpGetScenario {}", "deadbeef", "EmbeddedPdb", IsCompiled: true, DiffersFromCurrent: false));
        Assert.False(runSrc.DiffersFromCurrent);
        RoundTrip(new PlanWorkspaceState(new LoadPlan(), "p", new LoadPlan(), false, 3, "Staging"));
        RoundTrip(new Preset("p", DateTimeOffset.UtcNow, new LoadPlan()));
        RoundTrip(new StartRunRequest(new LoadPlan(), "Staging"));
        RoundTrip(new UploadScriptRequest("i", "f.cs", "code"));
        RoundTrip(new TestRunScriptRequest(new JsonObject { ["k"] = "v" }, "env", 5));
        RoundTrip(new TestRunPreflightRequest("env", 9));
        RoundTrip(new AddEntryRequest("scn"));
    }

    [Fact]
    public void Call_analytics_contracts_round_trip()
    {
        var sum = new CallEndpointSummaryDto("POST /pay", "POST", "shop.test", 120, 4, 2, 210, 480, 980, 95, 225, 420, false, [0, 1]);
        var endpoints = RoundTrip(new CallEndpointsResult([sum], 120, 4, 2));
        Assert.Single(endpoints.Endpoints);

        var detail = RoundTrip(new CallEndpointDetailDto(
            sum,
            30,
            [new CallTimelinePointDto(1.5, 0, 520, 210, 1, 1, 0, 11, 2, 0, 200, "POST /pay", null)],
            [new CallHistogramBucketDto(0, 250, 100, 0, 0), new CallHistogramBucketDto(250, 500, 20, 4, 2)],
            120,
            0,
            200,
            [new CallSampleDto(11, 2, "B3", 0, 1, 0, 1.5, 50, 520, 200, 42, null, "POST /pay", "https://shop.test/pay", "POST /pay", true, 210, 420)]));
        Assert.Equal("POST /pay", detail.Summary.Endpoint);
        Assert.Single(detail.Calls);
    }
}
