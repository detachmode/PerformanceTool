using Beesharp.Services;
using Beesharp.Services.Storage;

namespace Beesharp.Services;

/// <summary>
/// Read-only query service over <see cref="RunManager"/> (live run state) and <see cref="IRunStorage"/> (persisted runs),
/// backing <c>/api/runs/{runId}/summary</c>, <c>/api/runs/{runId}/bees</c>, and agent bridge <c>--card</c> specs (brain 0049, 0076).
/// </summary>
public sealed class RunQueryService(RunManager runs, IRunStorage storage)
{
    private const int MaxBeesScanned = 200_000;

    /// <summary>Gets summary information and per-entry figures for a live or stored run.</summary>
    public async Task<RunSummaryDto?> GetRunAsync(string runId, CancellationToken ct)
    {
        if (IsCurrent(runId)) return ToRunSummary(runs.GetCurrent());
        var data = await storage.GetRunAsync(runId, ct);
        if (data is null) return null;

        var entries = data.Plan.Scenarios.Select((c, i) =>
        {
            var mine = data.Bees.Where(b => b.Entry == i).ToList();
            return new RunEntryFiguresDto(
                i,
                string.IsNullOrWhiteSpace(c.Label) ? c.ScenarioId : c.Label,
                mine.Count,
                mine.Count,
                0,
                mine.Count(b => b.Error is not null),
                mine.Count(b => b.Error is null && b.SlowCalls > 0),
                mine.Sum(b => b.SlowCalls),
                0,
                c.EffectiveRatePerMinute());
        }).ToList();

        return new RunSummaryDto(
            data.RunId,
            data.State,
            data.ElapsedSeconds,
            data.StartedUtc,
            data.Bees.Count,
            entries.Sum(e => e.Failed),
            entries.Sum(e => e.SlowBees),
            data.TotalLogs,
            data.Error,
            entries);
    }

    /// <summary>Lists a page of bees for a run, ordered failed first, then slow, then ok, and by start time within each group.</summary>
    public async Task<RunBeePageDto> ListBeesAsync(string runId, int? entry, string? outcome, int offset, int limit, CancellationToken ct, int? failedStep = null)
    {
        var all = await AllBeesAsync(runId, ct);
        var norm = outcome?.Trim().ToLowerInvariant();
        var filtered = all.Where(b =>
            (entry is null || b.Entry == entry)
            && (failedStep is null || (b.Outcome == "failed" && b.FailedStep == failedStep))
            && norm switch
            {
                "failed" => b.Outcome == "failed",
                "slow" => b.Outcome == "slow",
                "ok" => b.Outcome == "ok",
                _ => true,
            });
        var ordered = filtered
            .OrderByDescending(b => b.Outcome == "failed")
            .ThenByDescending(b => b.Outcome == "slow")
            .ThenBy(b => b.StartedAt)
            .ToList();
        return new RunBeePageDto(ordered.Count, ordered.Skip(offset).Take(limit).ToList());
    }

    /// <summary>Gets compact bee summaries for specific 0-based bee sequence numbers in a run.</summary>
    public async Task<IReadOnlyList<RunBeeDto>> GetBeesAsync(string runId, IReadOnlyList<int> sequences, CancellationToken ct)
    {
        var wanted = sequences.ToHashSet();
        return (await AllBeesAsync(runId, ct)).Where(b => wanted.Contains(b.Sequence)).ToList();
    }

    /// <summary>Gets full execution details (calls and logs) for a single 0-based bee sequence.</summary>
    public async Task<StoredBeeDetail?> GetBeeDetailAsync(string runId, int sequence, CancellationToken ct)
    {
        if (IsCurrent(runId)) await storage.FlushAsync(ct);
        return await storage.GetBeeDetailAsync(runId, sequence, ct);
    }

    /// <summary>Resolves a short CLI card spec (e.g. <c>bee:run_id:42</c>, <c>run:run_id</c>, <c>logs:run_id</c>, <c>calls:run_id</c>, <c>timeline:run_id:1,2,3</c>) into a <see cref="ViewItemDto"/>.</summary>
    public async Task<ViewItemDto?> ResolveCardSpecAsync(string spec, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(spec)) return null;
        var parts = spec.Split(':', 3, StringSplitOptions.TrimEntries);
        var kind = parts[0].ToLowerInvariant();
        var runId = parts.Length >= 2 && !string.IsNullOrWhiteSpace(parts[1]) ? parts[1] : await LatestRunIdAsync(ct);
        if (string.IsNullOrEmpty(runId)) return null;
        var arg = parts.Length >= 3 ? parts[2] : null;

        var run = await GetRunAsync(runId, ct);
        if (run is null) return null;
        var labels = run.Entries.Select(e => e.Label).ToList();
        string LabelOf(int entry) => entry >= 0 && entry < labels.Count ? labels[entry] : $"Scenario {entry + 1}";

        switch (kind)
        {
            case ViewKinds.Run:
                return new ViewItemDto(
                    ViewKinds.Run,
                    $"Run {run.RunId}",
                    new ViewQueryDto(RunId: run.RunId),
                    Total: run.TotalBees,
                    Run: ToViewRun(run),
                    EntryLabels: labels);

            case ViewKinds.Bee when int.TryParse(arg, out var bee1) && bee1 >= 1:
            {
                var detail = await GetBeeDetailAsync(runId, bee1 - 1, ct);
                if (detail is null) return null;
                var slowCalls = detail.Calls.Count(c => c.Error is null && SlowCallRule.IsSlow(c.DurationMs, null, c.SlowThresholdMs));
                var outcome = detail.Error is not null ? "failed" : slowCalls > 0 ? "slow" : "ok";
                var vBee = new ViewBeeDto(bee1, detail.Entry + 1, LabelOf(detail.Entry), detail.StartedAt, detail.DurationMs, detail.StatusCode, outcome, detail.Error);
                var vCalls = detail.Calls.Take(20).Select(c => new ViewCallDto(
                    c.Name, c.OffsetMs, c.DurationMs, c.StatusCode, c.Error, c.Endpoint ?? c.Name,
                    c.Error is null && SlowCallRule.IsSlow(c.DurationMs, null, c.SlowThresholdMs))).ToList();
                return new ViewItemDto(
                    ViewKinds.Bee,
                    $"Bee B{bee1} · {LabelOf(detail.Entry)}",
                    new ViewQueryDto(RunId: runId, Entry: detail.Entry + 1, Bee: bee1),
                    Total: detail.Calls.Count,
                    Bee: new ViewBeeDetailDto(vBee, vCalls),
                    EntryLabels: labels);
            }

            case ViewKinds.Bees:
            {
                var outcome = string.IsNullOrWhiteSpace(arg) ? "failed" : arg.ToLowerInvariant();
                var page = await ListBeesAsync(runId, null, outcome, 0, 12, ct);
                var bees = page.Items.Select(b => new ViewBeeDto(b.Sequence + 1, b.Entry + 1, LabelOf(b.Entry), b.StartedAt, b.DurationMs, b.StatusCode, b.Outcome, b.Error)).ToList();
                return new ViewItemDto(
                    ViewKinds.Bees,
                    $"{outcome} bees ({page.Total})",
                    new ViewQueryDto(RunId: runId, Outcome: outcome),
                    Total: page.Total,
                    Bees: bees,
                    EntryLabels: labels);
            }

            case ViewKinds.Timeline when !string.IsNullOrWhiteSpace(arg):
            {
                var seqs = arg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => int.TryParse(s, out var n) && n >= 1 ? n - 1 : -1)
                    .Where(n => n >= 0)
                    .Take(60)
                    .ToList();
                if (seqs.Count == 0) return null;
                var found = await GetBeesAsync(runId, seqs, ct);
                var bees = found.Select(b => new ViewBeeDto(b.Sequence + 1, b.Entry + 1, LabelOf(b.Entry), b.StartedAt, b.DurationMs, b.StatusCode, b.Outcome, b.Error)).ToList();
                return new ViewItemDto(
                    ViewKinds.Timeline,
                    $"Timeline ({bees.Count} bees)",
                    new ViewQueryDto(RunId: runId),
                    Total: bees.Count,
                    Bees: bees,
                    EntryLabels: labels);
            }

            case ViewKinds.Logs:
            {
                if (IsCurrent(runId)) await storage.FlushAsync(ct);
                var page = await storage.QueryLogsAsync(runId, new LogQuery(null, null, null, null, null, null, null, string.IsNullOrWhiteSpace(arg) ? null : arg, 0, 8), ct);
                var lines = page.Items.Select(l => new ViewLogLineDto(l.Sequence + 1, $"B{l.Sequence + 1}", l.Entry + 1, l.AtSeconds, l.Level, l.Message, l.Exception)).ToList();
                return new ViewItemDto(
                    ViewKinds.Logs,
                    string.IsNullOrWhiteSpace(arg) ? $"Logs ({page.TotalCount})" : $"Logs matching \"{arg}\" ({page.TotalCount})",
                    new ViewQueryDto(RunId: runId, Search: string.IsNullOrWhiteSpace(arg) ? null : arg),
                    Total: page.TotalCount,
                    Logs: lines,
                    EntryLabels: labels);
            }

            case ViewKinds.Calls:
            {
                if (IsCurrent(runId)) await storage.FlushAsync(ct);
                var res = await storage.GetCallEndpointsAsync(runId, new CallEndpointsQuery(null, false, false, null, string.IsNullOrWhiteSpace(arg) ? null : arg), ct);
                var endpoints = res.Endpoints.Take(8).Select(e => new ViewCallEndpointDto(
                    e.Endpoint, e.Method ?? "", e.TotalCount, e.SlowCount, e.FailedCount, e.TypicalMs, e.P95Ms, e.MaxMs,
                    e.SlowThresholdMs ?? SlowCallRule.EffectiveThresholdMs(e.TypicalMs) ?? 0, e.HasCustomThreshold)).ToList();
                return new ViewItemDto(
                    ViewKinds.Calls,
                    string.IsNullOrWhiteSpace(arg) ? $"Calls ({res.TotalCalls})" : $"Calls · {arg}",
                    new ViewQueryDto(RunId: runId, Search: string.IsNullOrWhiteSpace(arg) ? null : arg),
                    Total: res.TotalCalls,
                    CallEndpoints: endpoints,
                    EntryLabels: labels);
            }

            default:
                return null;
        }
    }

    private async Task<string?> LatestRunIdAsync(CancellationToken ct)
    {
        var current = runs.GetCurrent(maxBees: 1);
        if (!string.IsNullOrEmpty(current.RunId)) return current.RunId;
        return (await storage.ListRunsAsync(1, ct)).FirstOrDefault()?.RunId;
    }

    private bool IsCurrent(string runId) => string.Equals(runs.GetCurrent(maxBees: 1).RunId, runId, StringComparison.Ordinal);

    private static RunSummaryDto? ToRunSummary(LiveRunStatusDto dto)
    {
        if (string.IsNullOrEmpty(dto.RunId)) return null;
        var entries = dto.Plan.Scenarios.Select((c, i) =>
        {
            var v = i < dto.Scenarios.Count ? dto.Scenarios[i] : new LiveScenarioViewDto(0, 0, 0, 0, 0, 0, 0);
            return new RunEntryFiguresDto(i, string.IsNullOrWhiteSpace(c.Label) ? c.ScenarioId : c.Label, v.Starts, v.Finished, v.InFlight, v.Failed, v.SlowBees, v.SlowCalls, v.Dropped, c.EffectiveRatePerMinute());
        }).ToList();
        return new RunSummaryDto(dto.RunId, dto.State, dto.ElapsedSeconds, dto.StartedUtc, entries.Sum(e => e.Finished), entries.Sum(e => e.Failed), entries.Sum(e => e.SlowBees),
            dto.TotalLogs, dto.Error, entries, dto.PreflightState, dto.PreflightError);
    }

    private static ViewRunDto ToViewRun(RunSummaryDto r) => new(
        r.RunId,
        r.State,
        r.ElapsedSeconds,
        r.TotalBees,
        r.FailedBees,
        r.SlowBees,
        r.TotalLogs,
        r.Entries.Select(e => new ViewEntryDto(e.Entry + 1, e.Label, e.Starts, e.Finished, e.InFlight, e.Failed, e.SlowBees, e.Dropped, e.BeesPerMinute)).ToList());

    private async Task<IReadOnlyList<RunBeeDto>> AllBeesAsync(string runId, CancellationToken ct)
    {
        if (IsCurrent(runId))
            return runs.GetCurrent(-1, 10_000).NewBees.Select(b => new RunBeeDto(b.Sequence, b.Entry, b.StartedAt, b.DurationMs, b.StatusCode, b.Bytes, b.Error, b.SlowCalls, b.FailedStep, b.FailedRep)).ToList();
        var data = await storage.GetRunAsync(runId, ct) ?? throw new KeyNotFoundException($"There is no run '{runId}'.");
        return data.Bees.Take(MaxBeesScanned).Select(b => new RunBeeDto(b.Sequence, b.Entry, b.StartedAt, b.DurationMs, b.StatusCode, b.Bytes, b.Error, b.SlowCalls, b.FailedStep, b.FailedRep)).ToList();
    }
}
