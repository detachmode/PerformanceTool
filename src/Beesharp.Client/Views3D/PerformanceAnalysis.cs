using Beesharp.Client.Runs;
using Beesharp.Client.Shared;

namespace Beesharp.Client.Views3D;

public sealed record LoadWindow(double From, double To, double Concurrent, int Completed, double P95, int Failed, int Slow)
{
    public double Throughput => Completed / (To - From);
    public double FailureRate => Completed == 0 ? 0 : Failed * 100d / Completed;
    public string Label => $"{From:0.##}–{To:0.##} s";
}

public sealed record EndpointRun(StoredRunSummary Run, Dictionary<string, CallEndpointSummaryDto> Endpoints)
{
    public string Label => Run.StartedUtc.ToLocalTime().ToString("dd MMM HH:mm:ss");
}

public static class PerformanceAnalysis
{
    // Concurrency is the area under the in-flight count divided by window width.
    // Charge partial edges directly and use a difference array for whole windows.
    public static LoadWindow[] Windows(RunSnapshot run, int count, int? entry)
    {
        if (run.Elapsed <= 0 || count < 1) return [];
        var width = run.Elapsed / count;
        var active = new double[count];
        var changes = new int[count + 1];
        var samples = Enumerable.Range(0, count).Select(_ => new List<double>()).ToArray();
        var failed = new int[count];
        var slow = new int[count];
        int Bucket(double t) => Math.Clamp((int)(t / width), 0, count - 1);
        void Accumulate(double start, double end)
        {
            start = Math.Max(0, start);
            end = Math.Min(run.Elapsed, end);
            if (end <= start) return;
            int a = Bucket(start), b = Bucket(end);
            if (a == b) active[a] += end - start;
            else
            {
                active[a] += (a + 1) * width - start;
                active[b] += end - b * width;
                changes[a + 1]++;
                changes[b]--;
            }
        }
        for (var i = 0; i < run.Count; i++)
        {
            if (entry.HasValue && entry != i) continue;
            foreach (var bee in run.Store.Bees(i))
            {
                var end = bee.StartedAt + bee.DurationMs / 1000d;
                Accumulate(bee.StartedAt, end);
                var b = Bucket(end);
                samples[b].Add(bee.DurationMs);
                if (bee.Failed) failed[b]++;
                else if (bee.SlowCalls > 0) slow[b]++;
            }
            if (run.BeesInFlight is { } flying && i < flying.Length)
                foreach (var bee in flying[i]) Accumulate(bee.StartedAt, run.Elapsed);
        }
        var result = new LoadWindow[count];
        int full = 0;
        for (int i = 0; i < count; i++)
        {
            full += changes[i];
            var values = samples[i];
            values.Sort();
            var p95 = values.Count == 0 ? 0 : values[(int)Math.Ceiling(values.Count * .95) - 1];
            result[i] = new(i * width, (i + 1) * width, full + active[i] / width, values.Count, p95, failed[i], slow[i]);
        }
        return result;
    }

    // A lead for investigation, not a capacity limit. Avoid comparing sparse p95 samples.
    public static int? PressureWindow(IReadOnlyList<LoadWindow> windows)
    {
        int? best = null;
        double largestIncrease = 0;
        for (int i = 1; i < windows.Count; i++)
        {
            var a = windows[i-1];
            var b = windows[i];
            if (a.Completed < 20 || b.Completed < 20 || a.P95 <= 0 || a.Concurrent <= 0) continue;
            if (b.Concurrent < 1.1 * a.Concurrent || b.Throughput > 1.05 * a.Throughput || b.P95 < 1.2 * a.P95) continue;
            if (b.P95 - a.P95 <= largestIncrease) continue;
            best = i;
            largestIncrease = b.P95 - a.P95;
        }
        return best;
    }

    public static JsScenePayload Load(LoadWindow[] windows)
    {
        string[] labels = ["In flight", "Bees / s", "p95", "Failed %"];
        int[][] colors = [[96,165,250], [52,211,153], [251,191,36], [250,87,104]];
        var cells = new List<JsSceneCell>();
        var lanes = new List<JsSceneLane>();
        for (int i = 0; i < labels.Length; i++)
        {
            var values = windows.Select(w => i switch { 0 => w.Concurrent, 1 => w.Throughput, 2 => w.P95, _ => w.FailureRate }).ToArray();
            var peak = values.DefaultIfEmpty().Max();
            string Number(double n) => i switch { 2 => Format.Ms(n), 3 => $"{n:0.#}%", _ => $"{n:0.##}" };
            lanes.Add(new(i, $"{labels[i]} · {Number(peak)}", false));
            for (int j = 0; j < windows.Length; j++)
            {
                var w = windows[j];
                if (w.Completed == 0 && (i >= 2 || w.Concurrent == 0)) continue;
                cells.Add(new(i, j, .12 + (peak > 0 ? 6 * values[j] / peak : 0), colors[i],
                    $"{labels[i]} · {w.Label}", [new("Value", Number(values[j])), new("Completed", $"{w.Completed}"),
                    new("Failed", $"{w.Failed}")], null, BadgeText: Number(values[j])));
            }
        }
        return new("load", 21, 12, windows.Length, lanes,
            windows.Length == 0 ? [] : Enumerable.Range(0, 6).Select(i => new TimeAxisTick(i / 5d, $"{windows[^1].To * i / 5:0.#}s")).ToList(), cells);
    }

    public static double Metric(CallEndpointSummaryDto e, CallsMatrixMetric metric) =>
        metric switch { CallsMatrixMetric.Avg => e.AvgMs, CallsMatrixMetric.Max => e.MaxMs, _ => e.P95Ms };

    public static JsScenePayload Compare(IReadOnlyList<EndpointRun> runs, int baseline, CallsMatrixMetric metric, int page)
    {
        if (runs.Count < 2) return new("regression", 20, 12, 0, [], [], []);
        var reference = runs[baseline].Endpoints;
        double? Delta(EndpointRun run, string key) =>
            reference.TryGetValue(key, out var b) && Metric(b, metric) > 0 && run.Endpoints.TryGetValue(key, out var e)
                ? (Metric(e, metric) / Metric(b, metric) - 1) * 100 : null;
        var keys = reference.Keys.Where(k => runs.Any(r => r != runs[baseline] && Delta(r,k).HasValue))
            .OrderByDescending(k => runs.Max(r => Delta(r,k))).ThenBy(k => k, StringComparer.Ordinal).ToArray();
        var columns = keys.Skip(page * 12).Take(12).ToArray();
        var cells = new List<JsSceneCell>();
        var peak = Math.Max(1, columns.SelectMany(k => runs.Select(r => Math.Abs(Delta(r,k) ?? 0))).DefaultIfEmpty().Max());
        for (int i = 0; i < runs.Count; i++)
        for (int j = 0; j < columns.Length; j++)
        {
            var key = columns[j];
            if (Delta(runs[i], key) is not double d) continue;
            var e = runs[i].Endpoints[key];
            var change = i == baseline ? "Base" : $"{d:+0.0;-0.0;0}%";
            int[] color = i == baseline ? [96,165,250] : d > 5 ? [250,90,98] : d < -5 ? [52,211,153] : [144,156,179];
            cells.Add(new(i, j, .24 + 6 * Math.Abs(d) / peak, color, e.Endpoint,
                [new("Run", runs[i].Label), new("Change", change), new("Baseline", Format.Ms(Metric(reference[key], metric))),
                 new(metric.ToString(), Format.Ms(Metric(e, metric))), new("Calls", $"{e.TotalCount}"), new("Failed", $"{e.FailedCount}")],
                null, BadgeText: change, AlertBadge: d > 5));
        }
        return new("regression", 22, 14, columns.Length,
            runs.Select((r,i) => new JsSceneLane(i, (i == baseline ? "Base · " : "") + r.Label, i == baseline)).ToList(),
            [], cells, StepHeaders: columns, ScaleMax: peak, TotalColumns: keys.Length);
    }
}
