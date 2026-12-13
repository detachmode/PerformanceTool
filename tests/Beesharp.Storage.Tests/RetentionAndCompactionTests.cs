using System.Text;
using System.Text.Json;
using DuckDB.NET.Data;
using Microsoft.Extensions.DependencyInjection;
using Beesharp.Contracts;
using Beesharp.Services;
using Beesharp.Services.Storage;

namespace Beesharp.Storage.Tests;

/// <summary>Tests for configurable DB size limit, 4-tier retention, progressive live shedding, DeleteRunAsync, and startup compaction (brain 0077).</summary>
public sealed class RetentionAndCompactionTests
{
    private static LoadPlan SimplePlan(string scenarioId = "http-get", string label = "Orders") => new()
    {
        DurationSeconds = 10,
        MaxConcurrency = 10,
        TimeoutSeconds = 5,
        Scenarios = [new ScenarioRunConfig { ScenarioId = scenarioId, Label = label, RatePerMinute = 60 }],
    };

    private static string TempDbPath() =>
        Path.Combine(Path.GetTempPath(), $"beesharp-ret-{Guid.NewGuid():N}.duckdb");

    private static void CleanupDb(string dbPath)
    {
        foreach (var suffix in new[] { "", ".wal", ".compact", ".compact.wal", ".bak" })
        {
            var p = dbPath + suffix;
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }

    private static StoredTrace MakeTrace(int seq, string traceId) => new(
        new TraceFetchDto(traceId, seq, TraceFetchStatus.Found, null, 2, 1, ["failed"], DateTimeOffset.UtcNow, false),
        [
            new TraceSpanDto(traceId, "span-1", null, "shop-api", "GET /orders", "Server", 1_000_000, 45.0, false, null, new Dictionary<string, string> { ["http.method"] = "GET" }),
            new TraceSpanDto(traceId, "span-2", "span-1", "payment-api", "POST /pay", "Client", 1_010_000, 25.0, false, null, null),
        ]);

    [Fact]
    public async Task StorageOptions_MaxSizeMb_DefaultsToUnlimited_AndConvertsToBytes()
    {
        var defaults = new StorageOptions();
        Assert.Null(defaults.MaxSizeMb);
        Assert.Null(defaults.ResolveMaxSizeBytes());

        Assert.Null(new StorageOptions { MaxSizeMb = 0 }.ResolveMaxSizeBytes());
        Assert.Null(new StorageOptions { MaxSizeMb = -10 }.ResolveMaxSizeBytes());
        Assert.Equal(512L * 1024 * 1024, new StorageOptions { MaxSizeMb = 512 }.ResolveMaxSizeBytes());

        var root = Path.Combine(Path.GetTempPath(), "beesharp-maxmb-" + Guid.NewGuid().ToString("N"));
        try
        {
            var opts = new StorageOptions { Root = root, MaxSizeMb = 256 };
            await using var sp = new ServiceCollection().AddBeesharpStorage(opts).BuildServiceProvider();
            var storage = Assert.IsType<DuckDbRunStorage>(sp.GetRequiredService<IRunStorage>());
            Assert.Equal(opts.ResolveDuckDbPath(), storage.DatabasePath);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public async Task SchemaV8_UpgradesOlderDatabaseInPlace()
    {
        var dbPath = TempDbPath();
        try
        {
            // Simulate a v7 database lacking trimmed_flags, pinned, and run_call_summaries
            using (var raw = new DuckDBConnection($"Data Source={dbPath}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE schema_meta (key VARCHAR PRIMARY KEY, value VARCHAR NOT NULL);
                    INSERT INTO schema_meta VALUES ('format', 'performancetool-run-db'), ('schema_version', '7');
                    CREATE TABLE runs (
                        run_id VARCHAR PRIMARY KEY,
                        started_utc VARCHAR NOT NULL,
                        finished_utc VARCHAR,
                        state VARCHAR NOT NULL,
                        elapsed_seconds DOUBLE NOT NULL,
                        plan_json VARCHAR NOT NULL,
                        error VARCHAR
                    );
                    INSERT INTO runs VALUES ('legacy-run', '2026-01-01T00:00:00Z', '2026-01-01T00:01:00Z', 'Finished', 60.0, '{}', NULL);
                    """;
                cmd.ExecuteNonQuery();
            }

            await using (var storage = new DuckDbRunStorage(dbPath))
            {
                Assert.Equal(8, DuckDbRunStorage.CurrentSchemaVersion);
                var runs = await storage.ListRunsAsync();
                Assert.Single(runs);
                Assert.Equal("legacy-run", runs[0].RunId);
                Assert.Equal(RunTrimmedFlags.None, runs[0].TrimmedFlags);

                var data = await storage.GetRunAsync("legacy-run");
                Assert.NotNull(data);
                Assert.Equal(RunTrimmedFlags.None, data!.TrimmedFlags);
            }

            using (var verify = new DuckDBConnection($"Data Source={dbPath}"))
            {
                verify.Open();
                using var cmd = verify.CreateCommand();
                cmd.CommandText = "SELECT value FROM schema_meta WHERE key = 'schema_version';";
                Assert.Equal("8", cmd.ExecuteScalar());

                cmd.CommandText = "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = 'run_call_summaries';";
                Assert.Equal(1L, Convert.ToInt64(cmd.ExecuteScalar()));

                cmd.CommandText = "SELECT trimmed_flags, pinned FROM runs WHERE run_id = 'legacy-run';";
                using var r = cmd.ExecuteReader();
                Assert.True(r.Read());
                Assert.Equal(0, r.GetInt32(0));
                Assert.False(r.GetBoolean(1));
            }
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task DeleteRunAsync_InMemory_RemovesRunAndReturnsExpectedBool()
    {
        await using var storage = new InMemoryRunStorage();
        storage.EnqueueRunStarted("r1", DateTimeOffset.UtcNow.AddMinutes(-2), SimplePlan());
        storage.EnqueueRunStarted("r2", DateTimeOffset.UtcNow.AddMinutes(-1), SimplePlan());

        Assert.True(await storage.DeleteRunAsync("r1"));
        Assert.False(await storage.DeleteRunAsync("r1"));
        Assert.False(await storage.DeleteRunAsync("non-existent"));

        var runs = await storage.ListRunsAsync();
        Assert.Single(runs);
        Assert.Equal("r2", runs[0].RunId);
        Assert.Null(await storage.GetRunAsync("r1"));
    }

    [Fact]
    public async Task DeleteRunAsync_DuckDb_RemovesAllTablesAndGcsOrphanSourceBlobs()
    {
        var dbPath = TempDbPath();
        try
        {
            await using (var storage = new DuckDbRunStorage(dbPath))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
                foreach (var (runId, uniqueSha, started) in new[] { ("run-1", "sha-only-1", t0), ("run-2", "sha-only-2", t0.AddMinutes(1)) })
                {
                    storage.EnqueueRunStarted(runId, started, SimplePlan());
                    storage.EnqueueBeeCompleted(runId, new ExecutionResult(
                        0, 0, 0.1, 100, 200, 128, null,
                        Calls: [new RecordedCall("GET /orders", 0, 100, 200, 128)],
                        Logs: [new RecordedLog(0.1, "Information", $"Log for {runId}", null, 0)]), 0, 0);
                    storage.EnqueueRunFinished(runId, started.AddSeconds(2), "Finished", 2.0, null);
                    await storage.FlushAsync();

                    await storage.SaveRuntimeDataAsync(runId, "{\"k\":\"v\"}");
                    await storage.SaveProgramRunAsync(runId, "preflight", new StoredProgramRunDto("Succeeded", "pre.cs", null, ["[INF] pre"]));
                    await storage.SaveTracesAsync(runId, [MakeTrace(0, $"trace-{runId}")]);
                    await storage.SaveRunSourcesAsync(runId,
                    [
                        new RunSourceSnapshotDto("scenario", "s1", "S1", "s1.cs", "code-shared", "sha-shared", "script", false),
                        new RunSourceSnapshotDto("scenario", "s2", "S2", "s2.cs", $"code-{runId}", uniqueSha, "script", false),
                    ]);
                }

                Assert.True(await storage.DeleteRunAsync("run-1"));
                Assert.False(await storage.DeleteRunAsync("run-1"));

                Assert.Null(await storage.GetRunAsync("run-1"));
                Assert.Null(await storage.GetRuntimeDataAsync("run-1"));
                Assert.Empty(await storage.GetRunSourcesAsync("run-1"));
                Assert.Empty(await storage.GetTraceFetchesAsync("run-1"));
                Assert.Empty(await storage.GetTraceSpansAsync("run-1"));
                Assert.Empty(await storage.GetCallFactsAsync("run-1"));
                Assert.Equal(0, (await storage.QueryLogsAsync("run-1", new LogQuery())).TotalCount);

                // run-2 and its shared/unique sources remain completely intact
                Assert.NotNull(await storage.GetRunAsync("run-2"));
                Assert.Equal(2, (await storage.GetRunSourcesAsync("run-2")).Count);
                Assert.Single(await storage.GetTraceFetchesAsync("run-2"));
            }

            // Verify orphan source_blob 'sha-only-1' was GC'd while 'sha-shared' and 'sha-only-2' remain
            using var raw = new DuckDBConnection($"Data Source={dbPath}");
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = "SELECT sha256 FROM source_blobs ORDER BY sha256;";
            var shas = new List<string>();
            using var r = cmd.ExecuteReader();
            while (r.Read()) shas.Add(r.GetString(0));
            Assert.Equal(["sha-only-2", "sha-shared"], shas);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Tier1_TrimsOkBeeLogs_KeepsFailedSlowHostAndProgramLogs()
    {
        var dbPath = TempDbPath();
        try
        {
            long simulatedSize = 500; // under 1000 limit initially
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                LogicalSizeOverride: () => simulatedSize);

            await using (var storage = new DuckDbRunStorage(dbPath, settings))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);

                storage.EnqueueRunStarted("run-old", t0, SimplePlan());
                storage.EnqueueHostLog("run-old", 0.0, "Information", "Host startup line");
                // ok bee
                storage.EnqueueBeeCompleted("run-old", new ExecutionResult(0, 0, 0.1, 50, 200, 64, null,
                    Logs: [new RecordedLog(0.1, "Information", "OK bee log", null, null)]), beeOutcome: 0, slowCalls: 0);
                // slow bee
                storage.EnqueueBeeCompleted("run-old", new ExecutionResult(1, 0, 0.2, 500, 200, 64, null,
                    Logs: [new RecordedLog(0.2, "Information", "Slow bee log", null, null)]), beeOutcome: 1, slowCalls: 1);
                // failed bee
                storage.EnqueueBeeCompleted("run-old", new ExecutionResult(2, 0, 0.3, 100, 500, 0, "boom",
                    Logs: [new RecordedLog(0.3, "Error", "Failed bee log", "stack", null)]), beeOutcome: 2, slowCalls: 0);
                storage.EnqueueRunFinished("run-old", t0.AddSeconds(5), "Finished", 5.0, null);
                await storage.FlushAsync();
                await storage.SaveProgramRunAsync("run-old", "preflight", new StoredProgramRunDto("Succeeded", "pre.cs", null, ["[INF] Preflight line"]));

                // Newer run so run-old is older
                storage.EnqueueRunStarted("run-new", t0.AddMinutes(5), SimplePlan());
                storage.EnqueueBeeCompleted("run-new", new ExecutionResult(0, 0, 0.1, 50, 200, 64, null,
                    Logs: [new RecordedLog(0.1, "Information", "Newer OK log", null, null)]), beeOutcome: 0, slowCalls: 0);
                storage.EnqueueRunFinished("run-new", t0.AddMinutes(5).AddSeconds(2), "Finished", 2.0, null);
                await storage.FlushAsync();
            }

            // Simulate size crossing 100% -> drops below 80% as soon as Tier 1 runs once
            var calls = 0;
            var settings2 = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                LogicalSizeOverride: () => ++calls == 1 ? 1200 : 700);
            await using var storage2 = new DuckDbRunStorage(dbPath, settings2);

            var oldLogs = (await storage2.QueryLogsAsync("run-old", new LogQuery(Limit: 100))).Items;
            Assert.DoesNotContain(oldLogs, l => l.Message == "OK bee log");
            Assert.Contains(oldLogs, l => l.Message == "Slow bee log");
            Assert.Contains(oldLogs, l => l.Message == "Failed bee log");
            Assert.Contains(oldLogs, l => l.Message == "Host startup line");
            Assert.Contains(oldLogs, l => l.Message.Contains("Preflight line"));

            var runs = await storage2.ListRunsAsync();
            var oldSummary = runs.Single(r => r.RunId == "run-old");
            var newSummary = runs.Single(r => r.RunId == "run-new");
            Assert.Equal(RunTrimmedFlags.OkLogs, oldSummary.TrimmedFlags);
            Assert.Equal(RunTrimmedFlags.None, newSummary.TrimmedFlags);
            Assert.Equal(1, (await storage2.QueryLogsAsync("run-new", new LogQuery())).TotalCount);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Tier2_DropsHeadersAndTraces_KeepsCalls()
    {
        var dbPath = TempDbPath();
        try
        {
            await using (var seed = new DuckDbRunStorage(dbPath))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
                seed.EnqueueRunStarted("run-old", t0, SimplePlan());
                seed.EnqueueBeeCompleted("run-old", new ExecutionResult(0, 0, 0.1, 80, 200, 128, null,
                    Calls: [new RecordedCall("GET /items", 0, 80, 200, 128, Headers: new Dictionary<string, string> { ["x-req"] = "secret-big-header" })],
                    Logs: [new RecordedLog(0.1, "Information", "OK log", null, 0)]), 0, 0);
                seed.EnqueueRunFinished("run-old", t0.AddSeconds(2), "Finished", 2.0, null);
                await seed.FlushAsync();
                await seed.SaveTracesAsync("run-old", [MakeTrace(0, "trace-old-1")]);
            }

            // Call 1 (initial check): 1200 (>1000) -> Tier 1 runs
            // Call 2 (after Tier 1): 1100 (>800) -> Tier 2 runs
            // Call 3 (after Tier 2): 700 (<=800) -> stops before Tier 3!
            var checkCount = 0;
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                LogicalSizeOverride: () => (++checkCount) switch { 1 => 1200, 2 => 1100, _ => 700 });

            await using var storage = new DuckDbRunStorage(dbPath, settings);

            var detail = await storage.GetBeeDetailAsync("run-old", 0);
            Assert.NotNull(detail);
            Assert.Single(detail!.Calls);
            Assert.Null(detail.Calls[0].Headers);
            Assert.Equal(80, detail.Calls[0].DurationMs);
            Assert.Empty(await storage.GetTraceFetchesAsync("run-old"));
            Assert.Empty(await storage.GetTraceSpansAsync("run-old"));

            var run = (await storage.ListRunsAsync()).Single();
            Assert.Equal(RunTrimmedFlags.OkLogs | RunTrimmedFlags.HeadersAndTraces, run.TrimmedFlags);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Tier3_SnapshotsCallSummaries_CapsFailedLogsPrioritizingDistinctErrors_AndKeepsMetadata()
    {
        var dbPath = TempDbPath();
        try
        {
            CallEndpointsResult originalEndpoints;
            await using (var seed = new DuckDbRunStorage(dbPath))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
                seed.EnqueueRunStarted("run-t3", t0, SimplePlan());
                seed.EnqueueHostLog("run-t3", 0.0, "Information", "Host log survives tier 3");

                // 1 ok bee + 1 slow bee
                seed.EnqueueBeeCompleted("run-t3", new ExecutionResult(0, 0, 0.1, 40, 200, 100, null,
                    Calls: [new RecordedCall("GET /products", 0, 40, 200, 100, Endpoint: "GET /products", Method: "GET", Host: "api.local")],
                    Logs: [new RecordedLog(0.1, "Information", "ok log", null, 0)]), 0, 0);
                seed.EnqueueBeeCompleted("run-t3", new ExecutionResult(1, 0, 0.2, 400, 200, 100, null,
                    Calls: [new RecordedCall("GET /products", 0, 400, 200, 100, Endpoint: "GET /products", Method: "GET", Host: "api.local", SlowThresholdMs: 200)],
                    Logs: [new RecordedLog(0.2, "Warning", "slow log", null, 0)]), 1, 1);

                // 8 failed bees across 3 distinct errors (sequences 2..9), 2 log lines each
                string[] errors = ["ErrA", "ErrA", "ErrA", "ErrA", "ErrB", "ErrB", "ErrC", "ErrA"];
                for (var i = 0; i < errors.Length; i++)
                {
                    var seq = i + 2;
                    seed.EnqueueBeeCompleted("run-t3", new ExecutionResult(seq, 0, 0.3 + i * 0.1, 150, 500, 0, errors[i],
                        Calls: [new RecordedCall("POST /checkout", 0, 150, 500, 0, errors[i], Endpoint: "POST /checkout", Method: "POST", Host: "api.local")],
                        Logs:
                        [
                            new RecordedLog(0.3 + i * 0.1, "Error", $"Failed with {errors[i]} line 1", "stack", 0),
                            new RecordedLog(0.31 + i * 0.1, "Error", $"Failed with {errors[i]} line 2", "stack", 0),
                        ]), 2, 0);
                }

                seed.EnqueueRunFinished("run-t3", t0.AddSeconds(5), "Finished", 5.0, null);
                await seed.FlushAsync();
                await seed.SaveRuntimeDataAsync("run-t3", "{\"token\":\"kept\"}");
                originalEndpoints = await seed.GetCallEndpointsAsync("run-t3", new CallEndpointsQuery());
            }

            // Force through Tiers 1, 2, 3 (only 1 run exists, so Tier 4 will NOT delete it)
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                Tier3MaxFailedBees: 4,
                Tier3MaxFailedLogLines: 8,
                LogicalSizeOverride: () => 1200);

            await using var storage = new DuckDbRunStorage(dbPath, settings);

            // Raw calls are gone
            Assert.Empty(await storage.GetCallFactsAsync("run-t3"));

            // GetCallEndpointsAsync falls back to run_call_summaries and returns exact metrics
            var fallbackEndpoints = await storage.GetCallEndpointsAsync("run-t3", new CallEndpointsQuery());
            Assert.Equal(originalEndpoints.TotalCalls, fallbackEndpoints.TotalCalls);
            Assert.Equal(originalEndpoints.TotalFailedCalls, fallbackEndpoints.TotalFailedCalls);
            Assert.Equal(originalEndpoints.Endpoints.Count, fallbackEndpoints.Endpoints.Count);

            // Filtering on snapshot also works
            var filtered = await storage.GetCallEndpointsAsync("run-t3", new CallEndpointsQuery(FailedOnly: true, Search: "checkout"));
            Assert.Single(filtered.Endpoints);
            Assert.Equal("POST /checkout", filtered.Endpoints[0].Endpoint);

            // Host log survived; ok/slow bee logs are gone
            var allLogs = (await storage.QueryLogsAsync("run-t3", new LogQuery(Limit: 100))).Items;
            Assert.Contains(allLogs, l => l.Entry == ProgramLogEntry.Host && l.Message == "Host log survives tier 3");
            Assert.DoesNotContain(allLogs, l => l.Entry >= 0 && !l.IsFailed);

            // Failed bee logs are capped to <= 4 bees / <= 8 lines AND all 3 distinct error messages survive!
            var failedBeeLogs = allLogs.Where(l => l.Entry >= 0 && l.IsFailed).ToList();
            Assert.True(failedBeeLogs.Count <= 8);
            Assert.True(failedBeeLogs.Select(l => l.Sequence).Distinct().Count() <= 4);
            Assert.Contains(failedBeeLogs, l => l.Message.Contains("ErrA"));
            Assert.Contains(failedBeeLogs, l => l.Message.Contains("ErrB"));
            Assert.Contains(failedBeeLogs, l => l.Message.Contains("ErrC"));

            // Bees summary & runtime data survived
            var runData = await storage.GetRunAsync("run-t3");
            Assert.NotNull(runData);
            Assert.Equal(10, runData!.Bees.Count);
            Assert.Equal(RunTrimmedFlags.OkLogs | RunTrimmedFlags.HeadersAndTraces | RunTrimmedFlags.SummaryOnly, runData.TrimmedFlags);
            Assert.Equal("{\"token\":\"kept\"}", await storage.GetRuntimeDataAsync("run-t3"));
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task Tier4_DeletesOldestUnpinnedRuns_AndNeverDeletesPinnedActiveOrNewestRun()
    {
        var dbPath = TempDbPath();
        try
        {
            await using (var seed = new DuckDbRunStorage(dbPath))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-30);
                foreach (var (id, offsetMin) in new[] { ("run-pinned", 0), ("run-old-1", 5), ("run-old-2", 10), ("run-newest", 15) })
                {
                    seed.EnqueueRunStarted(id, t0.AddMinutes(offsetMin), SimplePlan());
                    seed.EnqueueBeeCompleted(id, new ExecutionResult(0, 0, 0.1, 50, 200, 64, null,
                        Logs: [new RecordedLog(0.1, "Information", $"Log {id}", null, null)]), 0, 0);
                    seed.EnqueueRunFinished(id, t0.AddMinutes(offsetMin).AddSeconds(2), "Finished", 2.0, null);
                }
                await seed.FlushAsync();
            }

            // Pin the oldest run
            using (var raw = new DuckDBConnection($"Data Source={dbPath}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "UPDATE runs SET pinned = TRUE WHERE run_id = 'run-pinned';";
                cmd.ExecuteNonQuery();
            }

            // Always over limit -> Tier 4 deletes run-old-1 and run-old-2, keeps run-pinned (untouched) and run-newest (trimmed Tiers 1-3, never deleted)
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                LogicalSizeOverride: () => 5000);

            await using var storage = new DuckDbRunStorage(dbPath, settings);
            var runs = await storage.ListRunsAsync();
            var ids = runs.Select(r => r.RunId).OrderBy(x => x).ToArray();
            Assert.Equal(["run-newest", "run-pinned"], ids);

            var pinned = runs.Single(r => r.RunId == "run-pinned");
            Assert.Equal(RunTrimmedFlags.None, pinned.TrimmedFlags);
            Assert.Equal(1, (await storage.QueryLogsAsync("run-pinned", new LogQuery())).TotalCount);

            var newest = runs.Single(r => r.RunId == "run-newest");
            Assert.Equal(RunTrimmedFlags.OkLogs | RunTrimmedFlags.HeadersAndTraces | RunTrimmedFlags.SummaryOnly, newest.TrimmedFlags);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ProgressiveLiveShedding_Stages1_2_3_AndResetOnFinish()
    {
        var dbPath = TempDbPath();
        try
        {
            long simulatedSize = 500; // under 1000 limit initially
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                PeriodicCheckInterval: TimeSpan.FromHours(1), // manual trigger via RunRetentionNow()
                LogicalSizeOverride: () => simulatedSize);

            await using var storage = new DuckDbRunStorage(dbPath, settings);
            var t0 = DateTimeOffset.UtcNow;
            storage.EnqueueRunStarted("run-live", t0, SimplePlan());
            await storage.FlushAsync();
            Assert.Equal(0, storage.CurrentLiveShedStage);

            // Stage 1 (> 100%, <= 115%): skip ok bee logs; keep slow & failed bee logs, calls & headers
            simulatedSize = 1050;
            storage.RunRetentionNow();
            Assert.Equal(1, storage.CurrentLiveShedStage);

            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(0, 0, 0.1, 30, 200, 64, null,
                Calls: [new RecordedCall("GET /ok", 0, 30, 200, 64, Headers: new Dictionary<string, string> { ["h"] = "v1" })],
                Logs: [new RecordedLog(0.1, "Information", "s1-ok-log", null, 0)]), beeOutcome: 0, slowCalls: 0);
            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(1, 0, 0.2, 300, 200, 64, null,
                Logs: [new RecordedLog(0.2, "Warning", "s1-slow-log", null, null)]), beeOutcome: 1, slowCalls: 1);
            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(2, 0, 0.3, 100, 500, 0, "err",
                Logs: [new RecordedLog(0.3, "Error", "s1-fail-log", "stack", null)]), beeOutcome: 2, slowCalls: 0);
            await storage.FlushAsync();

            var s1OkDetail = await storage.GetBeeDetailAsync("run-live", 0);
            Assert.NotNull(s1OkDetail);
            Assert.Empty(s1OkDetail!.Logs); // ok bee logs skipped
            Assert.Single(s1OkDetail.Calls);
            Assert.NotNull(s1OkDetail.Calls[0].Headers); // headers still kept in stage 1
            Assert.Single((await storage.GetBeeDetailAsync("run-live", 1))!.Logs); // slow kept
            Assert.Single((await storage.GetBeeDetailAsync("run-live", 2))!.Logs); // failed kept

            // Stage 2 (> 115%, <= 135%): also drop headers, skip slow bee logs, skip traces
            simulatedSize = 1200;
            storage.RunRetentionNow();
            Assert.Equal(2, storage.CurrentLiveShedStage);

            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(3, 0, 0.4, 300, 200, 64, null,
                Calls: [new RecordedCall("GET /slow", 0, 300, 200, 64, Headers: new Dictionary<string, string> { ["h"] = "v2" })],
                Logs: [new RecordedLog(0.4, "Warning", "s2-slow-log", null, 0)]), beeOutcome: 1, slowCalls: 1);
            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(4, 0, 0.5, 100, 500, 0, "err2",
                Logs: [new RecordedLog(0.5, "Error", "s2-fail-log", "stack", null)]), beeOutcome: 2, slowCalls: 0);
            await storage.FlushAsync();
            await storage.SaveTracesAsync("run-live", [MakeTrace(4, "trace-shed")]);

            var s2SlowDetail = await storage.GetBeeDetailAsync("run-live", 3);
            Assert.Single(s2SlowDetail!.Calls);
            Assert.Null(s2SlowDetail.Calls[0].Headers); // headers dropped
            Assert.Empty(s2SlowDetail.Logs); // slow logs skipped
            Assert.Single((await storage.GetBeeDetailAsync("run-live", 4))!.Logs); // failed logs still kept
            Assert.Empty(await storage.GetTraceFetchesAsync("run-live")); // traces skipped

            // Stage 3 (> 135%): skip new logs and calls; keep bee summary rows
            simulatedSize = 1400;
            storage.RunRetentionNow();
            Assert.Equal(3, storage.CurrentLiveShedStage);

            storage.EnqueueBeeCompleted("run-live", new ExecutionResult(5, 0, 0.6, 100, 500, 0, "err3",
                Calls: [new RecordedCall("GET /dropped", 0, 100, 500, 0, "err3")],
                Logs: [new RecordedLog(0.6, "Error", "s3-fail-log", "stack", 0)]), beeOutcome: 2, slowCalls: 0);
            await storage.FlushAsync();

            var s3Detail = await storage.GetBeeDetailAsync("run-live", 5);
            Assert.NotNull(s3Detail); // bee summary row kept
            Assert.Empty(s3Detail!.Calls); // calls skipped
            Assert.Empty(s3Detail.Logs); // logs skipped

            // Verify LiveShedding flag + Warning host logs
            var hostLogs = (await storage.QueryLogsAsync("run-live", new LogQuery(Entry: ProgramLogEntry.Host, Levels: ["Warning"]))).Items;
            Assert.True(hostLogs.Count >= 3);
            Assert.All(hostLogs, l => Assert.Contains("Beesharp.Storage", l.Message));

            var summary = (await storage.ListRunsAsync()).Single();
            Assert.True((summary.TrimmedFlags & RunTrimmedFlags.LiveShedding) != 0);

            // Reset size under limit and finish run -> stage resets to 0
            simulatedSize = 500;
            storage.EnqueueRunFinished("run-live", t0.AddSeconds(5), "Finished", 5.0, null);
            await storage.FlushAsync();
            Assert.Equal(0, storage.CurrentLiveShedStage);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task ImportRunAsync_TriggersRetentionCleanup()
    {
        var dbPath = TempDbPath();
        try
        {
            long simulatedSize = 500;
            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1000,
                LogicalSizeOverride: () => simulatedSize);

            await using var storage = new DuckDbRunStorage(dbPath, settings);
            var t0 = DateTimeOffset.UtcNow.AddMinutes(-10);
            storage.EnqueueRunStarted("run-existing", t0, SimplePlan());
            storage.EnqueueBeeCompleted("run-existing", new ExecutionResult(0, 0, 0.1, 50, 200, 64, null,
                Logs: [new RecordedLog(0.1, "Information", "existing ok log", null, null)]), 0, 0);
            storage.EnqueueRunFinished("run-existing", t0.AddSeconds(1), "Finished", 1.0, null);
            await storage.FlushAsync();

            // Now cross the limit and import a newer run via JSON
            simulatedSize = 1500;
            var importPayload = JsonSerializer.Serialize(new
            {
                runId = "run-imported",
                startedUtc = t0.AddMinutes(5).ToString("O"),
                finishedUtc = t0.AddMinutes(5).AddSeconds(2).ToString("O"),
                state = "Finished",
                elapsedSeconds = 2.0,
                plan = SimplePlan(),
                bees = Array.Empty<object>(),
                calls = Array.Empty<object>(),
                logs = Array.Empty<object>(),
            });
            using var ms = new MemoryStream(Encoding.UTF8.GetBytes(importPayload));
            var imported = await storage.ImportRunAsync("run-imported.json", ms);
            Assert.Equal("run-imported", imported.RunId);

            // Old run should have been evicted by Tier 4 after import
            var runs = await storage.ListRunsAsync();
            Assert.Single(runs);
            Assert.Equal("run-imported", runs[0].RunId);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task StartupPhysicalCompaction_ShrinksFileOnDisk_PreservesData_AndCleansCrashArtifacts()
    {
        var dbPath = TempDbPath();
        try
        {
            // Phase 1: create an unlimited DB and write several MB of unique log text across 2 runs
            await using (var storage = new DuckDbRunStorage(dbPath))
            {
                var t0 = DateTimeOffset.UtcNow.AddMinutes(-20);
                var rng = new Random(42);
                var payloadBuf = new char[512];

                foreach (var (runId, offsetMin, beeCount) in new[] { ("run-big-old", 0, 4000), ("run-small-new", 10, 5) })
                {
                    storage.EnqueueRunStarted(runId, t0.AddMinutes(offsetMin), SimplePlan());
                    for (var i = 0; i < beeCount; i++)
                    {
                        var logs = new List<RecordedLog>(5);
                        for (var j = 0; j < 5; j++)
                        {
                            for (var c = 0; c < payloadBuf.Length; c++)
                                payloadBuf[c] = (char)('a' + rng.Next(26));
                            logs.Add(new RecordedLog(i * 0.01, "Information", new string(payloadBuf), null, 0));
                        }
                        storage.EnqueueBeeCompleted(runId, new ExecutionResult(i, 0, i * 0.01, 50, 200, 100, null,
                            Calls: [new RecordedCall("GET /items", 0, 50, 200, 100, Endpoint: "GET /items", Method: "GET")],
                            Logs: logs), 0, 0);
                    }
                    storage.EnqueueRunFinished(runId, t0.AddMinutes(offsetMin).AddSeconds(10), "Finished", 10.0, null);
                }
                await storage.FlushAsync();
            }

            // Upgrade an indexed database and exercise bulk deletion with real persisted indexes.
            using (var raw = new DuckDBConnection($"Data Source={dbPath}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = """
                    CREATE INDEX idx_logs_run_seq ON logs(run_id, sequence);
                    CREATE INDEX idx_calls_run_seq ON calls(run_id, sequence);
                    CREATE INDEX idx_bees_run_seq ON bees(run_id, sequence);
                    CHECKPOINT;
                    """;
                cmd.ExecuteNonQuery();
            }
            var sizeBeforeCompaction = new FileInfo(dbPath).Length;
            Assert.True(sizeBeforeCompaction > 1_500_000, $"Expected seeded DB > 1.5 MB, got {sizeBeforeCompaction} bytes.");

            // Plant a leftover .compact artifact from a simulated prior crash
            var compactPath = dbPath + ".compact";
            await File.WriteAllTextAsync(compactPath, "leftover-crash-file");

            // Phase 2: reopen with a 1 MB real limit (no LogicalSizeOverride) -> startup logical cleanup + physical compaction
            await using (var compacted = new DuckDbRunStorage(dbPath, maxSizeBytes: 1L * 1024 * 1024))
            {
                Assert.False(File.Exists(compactPath));
                Assert.False(File.Exists(dbPath + ".bak"));

                var runs = await compacted.ListRunsAsync();
                Assert.Single(runs);
                Assert.Equal("run-small-new", runs[0].RunId);
                Assert.Equal(5, runs[0].TotalBees);

                // Even if Tier 3 ran on run-small-new or didn't, GetCallEndpointsAsync works!
                var endpoints = await compacted.GetCallEndpointsAsync("run-small-new", new CallEndpointsQuery());
                Assert.Equal(5, endpoints.TotalCalls);
            }

            using (var raw = new DuckDBConnection($"Data Source={dbPath}"))
            {
                raw.Open();
                using var cmd = raw.CreateCommand();
                cmd.CommandText = "SELECT count(*) FROM duckdb_indexes() WHERE index_name LIKE 'idx_%';";
                Assert.Equal(0L, cmd.ExecuteScalar());
            }
            var sizeAfterCompaction = new FileInfo(dbPath).Length;
            Assert.True(sizeAfterCompaction < sizeBeforeCompaction,
                $"Expected compacted DB ({sizeAfterCompaction} bytes) to be smaller than original ({sizeBeforeCompaction} bytes).");
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task StartupCrashRecovery_RestoresBakWhenMainDbMissing()
    {
        var dbPath = TempDbPath();
        try
        {
            await using (var storage = new DuckDbRunStorage(dbPath))
            {
                storage.EnqueueRunStarted("run-recovered", DateTimeOffset.UtcNow, SimplePlan());
                storage.EnqueueRunFinished("run-recovered", DateTimeOffset.UtcNow.AddSeconds(1), "Finished", 1.0, null);
                await storage.FlushAsync();
            }

            // Simulate crash mid-swap: .duckdb missing, .bak holds the database
            File.Move(dbPath, dbPath + ".bak");
            Assert.False(File.Exists(dbPath));

            await using var recovered = new DuckDbRunStorage(dbPath);
            Assert.True(File.Exists(dbPath));
            Assert.False(File.Exists(dbPath + ".bak"));
            var runs = await recovered.ListRunsAsync();
            Assert.Single(runs);
            Assert.Equal("run-recovered", runs[0].RunId);
        }
        finally { CleanupDb(dbPath); }
    }

    [Fact]
    public async Task StartupCompaction_SkipsGracefullyWhenDiskSpaceInsufficient()
    {
        var dbPath = TempDbPath();
        try
        {
            await using (var seed = new DuckDbRunStorage(dbPath))
            {
                seed.EnqueueRunStarted("run-keep", DateTimeOffset.UtcNow, SimplePlan());
                seed.EnqueueRunFinished("run-keep", DateTimeOffset.UtcNow.AddSeconds(1), "Finished", 1.0, null);
                await seed.FlushAsync();
            }

            var settings = new DuckDbRetentionSettings(
                MaxSizeBytes: 1024,
                AvailableFreeSpaceOverride: () => 0); // zero free disk space

            await using var storage = new DuckDbRunStorage(dbPath, settings);
            var runs = await storage.ListRunsAsync();
            Assert.Single(runs);
            Assert.Equal("run-keep", runs[0].RunId);
        }
        finally { CleanupDb(dbPath); }
    }
}
