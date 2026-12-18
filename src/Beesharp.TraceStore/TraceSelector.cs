namespace Beesharp.Services.TraceStore;

/// <summary>One call of a finished bee, as the selection sees it.</summary>
/// <param name="Endpoint">The normalized endpoint.</param>
/// <param name="DurationMs">The call's duration.</param>
/// <param name="IsSlow">Whether the run's slow rule judged the call slow.</param>
/// <param name="Failed">Whether the call failed.</param>
/// <param name="Entry">Zero-based scenario entry index.</param>
/// <param name="Step">Zero-based step index.</param>
public sealed record TraceCallObservation(string Endpoint, double DurationMs, bool IsSlow, bool Failed, int Entry = 0, int Step = 0);

/// <summary>A finished bee, as the selection sees it.</summary>
/// <param name="TraceId">The bee's trace ID; a bee without one (tracing off) is ignored.</param>
/// <param name="Sequence">Zero-based bee sequence.</param>
/// <param name="Failed">Whether the bee failed (not: was canceled by a stop).</param>
/// <param name="EndedUtc">When the bee ended.</param>
/// <param name="Calls">The bee's calls.</param>
/// <param name="Entry">Zero-based scenario entry index.</param>
public sealed record TraceBeeObservation(string? TraceId, int Sequence, bool Failed, DateTimeOffset EndedUtc, IReadOnlyList<TraceCallObservation> Calls, int Entry = 0);

/// <summary>A trace chosen for fetching and why.</summary>
/// <param name="TraceId">The trace ID.</param>
/// <param name="Sequence">Zero-based bee sequence.</param>
/// <param name="EndedUtc">When the bee ended.</param>
/// <param name="Reasons">Why it was chosen: <c>failed</c>, <c>slowest GET /x</c>, <c>typical GET /x</c>.</param>
public sealed record TraceCandidate(string TraceId, int Sequence, DateTimeOffset EndedUtc, IReadOnlyList<string> Reasons);

/// <summary>
/// Chooses which traces to fetch (brain 0065), as bees finish: all failed bees (capped), the slowest few slow calls per endpoint, and a few typical calls
/// per endpoint (nearest to the median, picked from a bounded random sample) as the baseline for "slow vs normal". Memory stays bounded however long the run is.
/// The order of <see cref="Select"/> is the priority when the per-run cap bites: failed first, then the slowest of every endpoint, then typical.
/// </summary>
public sealed class TraceSelector
{
    private sealed record Entry(string TraceId, int Sequence, DateTimeOffset EndedUtc, double DurationMs);
    private readonly record struct BucketKey(int Entry, int Step, string Endpoint);

    private sealed class EndpointState
    {
        public List<Entry> Slowest { get; } = [];
        public List<Entry> Sample { get; } = [];
        public long Seen { get; set; }
    }

    private readonly TraceFetchOptions options;
    private readonly Random random;
    private readonly Lock sync = new();
    private readonly List<Entry> failed = [];
    private readonly Dictionary<BucketKey, EndpointState> endpoints = [];
    private readonly int sampleSize;

    /// <summary>Creates a selector.</summary>
    /// <param name="options">The caps and counts.</param>
    /// <param name="seed">Seed of the random sample of typical calls (tests pass a fixed one).</param>
    public TraceSelector(TraceFetchOptions options, int seed = 20261126)
    {
        this.options = options;
        random = new Random(seed);
        sampleSize = Math.Max(20, options.TypicalPerEndpoint * 8);
    }

    /// <summary>Takes a finished bee into account. Cheap: bounded work per call, no I/O.</summary>
    /// <param name="bee">The bee.</param>
    public void Observe(TraceBeeObservation bee)
    {
        if (string.IsNullOrEmpty(bee.TraceId)) return;
        lock (sync)
        {
            if (bee.Failed && failed.Count < options.MaxFailed)
                failed.Add(new Entry(bee.TraceId, bee.Sequence, bee.EndedUtc, 0));

            foreach (var call in bee.Calls)
            {
                if (call.Failed) continue;
                var key = new BucketKey(call.Entry, call.Step, call.Endpoint);
                if (!endpoints.TryGetValue(key, out var state))
                {
                    if (endpoints.Count >= options.MaxEndpoints) continue;
                    endpoints[key] = state = new EndpointState();
                }
                var entry = new Entry(bee.TraceId, bee.Sequence, bee.EndedUtc, call.DurationMs);
                if (call.IsSlow)
                {
                    if (options.SlowestPerEndpoint <= 0) continue;
                    var slowest = state.Slowest;
                    if (slowest.Count < options.SlowestPerEndpoint || call.DurationMs > slowest[^1].DurationMs)
                    {
                        if (slowest.Any(e => e.TraceId == bee.TraceId && e.DurationMs >= call.DurationMs)) continue;
                        slowest.Add(entry);
                        slowest.Sort((a, b) => b.DurationMs.CompareTo(a.DurationMs));
                        if (slowest.Count > options.SlowestPerEndpoint) slowest.RemoveAt(slowest.Count - 1);
                    }
                }
                else
                {
                    state.Seen++;
                    if (state.Sample.Count < sampleSize) state.Sample.Add(entry);
                    else if (random.NextInt64(state.Seen) is var j && j < sampleSize) state.Sample[(int)j] = entry;
                }
            }
        }
    }

    /// <summary>
    /// The traces to fetch now, in priority order, at most <see cref="TraceFetchOptions.MaxTraces"/>. Changes as the run goes on (a slower call replaces a less slow one).
    /// During the run an endpoint's typical calls are only chosen once <see cref="TraceFetchOptions.TypicalMinSample"/> calls were seen (a baseline from three calls is no baseline);
    /// <paramref name="final"/> chooses them whatever the sample.
    /// </summary>
    /// <param name="final">The run is over: choose typical calls of every endpoint.</param>
    /// <returns>The candidates, each trace once with all its reasons.</returns>
    public IReadOnlyList<TraceCandidate> Select(bool final = false)
    {
        lock (sync)
        {
            var order = new List<string>();
            var byTrace = new Dictionary<string, (Entry Entry, List<string> Reasons)>(StringComparer.Ordinal);
            void Add(Entry entry, string reason)
            {
                if (!byTrace.TryGetValue(entry.TraceId, out var found))
                {
                    byTrace[entry.TraceId] = (entry, [reason]);
                    order.Add(entry.TraceId);
                }
                else if (!found.Reasons.Contains(reason)) found.Reasons.Add(reason);
            }

            foreach (var entry in failed) Add(entry, "failed");

            var keys = endpoints.Keys
                .OrderBy(k => k.Endpoint, StringComparer.Ordinal)
                .ThenBy(k => k.Entry)
                .ThenBy(k => k.Step)
                .ToList();
            for (var rank = 0; rank < options.SlowestPerEndpoint; rank++)
                foreach (var key in keys)
                    if (rank < endpoints[key].Slowest.Count) Add(endpoints[key].Slowest[rank], "slowest " + key.Endpoint);

            var typical = keys.ToDictionary(k => k, k => final || endpoints[k].Sample.Count >= options.TypicalMinSample ? NearestToMedian(endpoints[k].Sample) : []);
            var typicalSelected = new HashSet<string>(StringComparer.Ordinal);
            var typicalCovered = keys.ToDictionary(k => k, _ => 0);
            for (var rank = 0; rank < options.TypicalPerEndpoint; rank++)
            {
                foreach (var key in keys)
                {
                    if (typicalCovered[key] >= options.TypicalPerEndpoint) continue;
                    if (rank >= typical[key].Count) continue;

                    // Reuse a typical bee trace already selected for another step of the same scenario when it also covers this bucket.
                    var existing = endpoints[key].Sample.FirstOrDefault(e =>
                        typicalSelected.Contains(e.TraceId)
                        && (!byTrace.TryGetValue(e.TraceId, out var cur) || !cur.Reasons.Contains("typical " + key.Endpoint)));
                    var pick = existing ?? typical[key].FirstOrDefault(e =>
                        !byTrace.TryGetValue(e.TraceId, out var cur) || !cur.Reasons.Contains("typical " + key.Endpoint));
                    if (pick is null) continue;

                    Add(pick, "typical " + key.Endpoint);
                    typicalSelected.Add(pick.TraceId);
                    typicalCovered[key]++;
                }
            }

            return order.Take(Math.Max(0, options.MaxTraces))
                .Select(id => new TraceCandidate(id, byTrace[id].Entry.Sequence, byTrace[id].Entry.EndedUtc, byTrace[id].Reasons))
                .ToList();
        }
    }

    private List<Entry> NearestToMedian(List<Entry> sample)
    {
        if (sample.Count == 0 || options.TypicalPerEndpoint <= 0) return [];
        var sorted = sample.OrderBy(e => e.DurationMs).ToList();
        var median = sorted[(sorted.Count - 1) / 2].DurationMs;
        return sample.OrderBy(e => Math.Abs(e.DurationMs - median)).ThenBy(e => e.Sequence)
            .DistinctBy(e => e.TraceId).Take(options.TypicalPerEndpoint).ToList();
    }
}
