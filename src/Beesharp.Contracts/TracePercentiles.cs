using Beesharp.Services.Scenarios;

namespace Beesharp.Contracts;

/// <summary>A saved example of an endpoint call or downstream span. Sequence is zero-based.</summary>
public sealed record TraceExample(int Sequence, string SpanId, double DurationMs);

/// <summary>Nearest-rank duration and the closest inspectable example, if one was captured.</summary>
public sealed record TracePercentile(int Rank, double DurationMs, TraceExample? Example);

/// <summary>The population and examples used by the span inspector.</summary>
public sealed record TracePercentiles(string Endpoint, bool SavedSpansOnly, int Count, bool FailuresOnly,
    IReadOnlyList<TracePercentile> Points)
{
    /// <summary>Maximum span count shared by percentile links and the waterfall.</summary>
    public const int ViewLimit = 500;

    private readonly record struct Sample(double Duration, bool Failed, string? Trace, string? Span);

    /// <summary>Use recorded call durations when the span belongs to a call. Otherwise compare the same downstream operation.</summary>
    public static TracePercentiles? Build(string traceId, string spanId, IReadOnlyList<CallFact> calls,
        IReadOnlyList<TraceSpanDto> spans, IReadOnlyList<TraceFetchDto> fetches)
    {
        var selected = spans.FirstOrDefault(s => s.TraceId == traceId && s.SpanId == spanId);
        if (selected is null) return null;
        var sequences = fetches.Where(f => f.Status == TraceFetchStatus.Found).ToDictionary(f => f.TraceId, f => f.Sequence);
        var visible = new HashSet<(string Trace, string Span)>();
        foreach (var group in spans.GroupBy(s => s.TraceId))
        {
            if (!sequences.ContainsKey(group.Key)) continue;
            // A large waterfall retains the most expensive spans and their ancestors.
            if (group.Count() > ViewLimit)
            {
                var view = TraceAnalytics.BuildView("", group.Key, group.ToList(), null, null, null, maxSpans: ViewLimit);
                foreach (var row in view.Spans) visible.Add((group.Key, row.SpanId));
            }
            else foreach (var row in group) visible.Add((group.Key, row.SpanId));
        }

        string endpoint;
        List<Sample> samples;
        var call = calls.FirstOrDefault(c => c.TraceId == traceId && c.SpanId == spanId);
        var downstream = call.SpanId is null;
        if (!downstream)
        {
            var map = EndpointGrouper.BuildMap(calls.Select(c => (c.NormalizedEndpoint, c.Host)));
            endpoint = CallAnalytics.CanonicalOf(map, call);
            samples = calls.Where(c => StringComparer.OrdinalIgnoreCase.Equals(CallAnalytics.CanonicalOf(map, c), endpoint))
                .Select(c => new Sample(c.DurationMs, c.Error != null, c.TraceId, c.SpanId)).ToList();
        }
        else
        {
            endpoint = Operation(selected.Name, selected.Attributes);
            var destination = Destination(selected.Attributes);
            samples = spans.Where(s => s.Service == selected.Service && s.Kind == selected.Kind &&
                    Operation(s.Name, s.Attributes) == endpoint && Destination(s.Attributes) == destination)
                .Select(s => new Sample(s.DurationMs, s.IsError, s.TraceId, s.SpanId)).ToList();
        }

        // Match the Calls page's successful-call baseline and all-failed fallback.
        var failuresOnly = samples.All(s => s.Failed);
        if (!failuresOnly) samples.RemoveAll(s => s.Failed);
        samples.Sort((a, b) => a.Duration.CompareTo(b.Duration));
        var examples = samples.Where(s => s.Trace != null && s.Span != null && visible.Contains((s.Trace, s.Span)))
            .Select(s => new TraceExample(sequences[s.Trace!], s.Span!, s.Duration)).ToList();

        TracePercentile Point(int rank)
        {
            var duration = samples[(int)Math.Ceiling(rank / 100d * samples.Count) - 1].Duration;
            var nearest = examples.MinBy(e => (Math.Abs(e.DurationMs - duration), e.Sequence, e.SpanId));
            return new(rank, duration, nearest);
        }
        return new(endpoint, downstream, samples.Count, failuresOnly, [Point(50), Point(95), Point(99)]);
    }

    /// <summary>Show the same route used for comparison, omitting URL query data.</summary>
    public static string Operation(TraceSpanViewDto span) => Operation(span.Name, span.Attributes);

    private static Uri? RequestUri(IReadOnlyDictionary<string, string>? tags) =>
        Uri.TryCreate(tags?.GetValueOrDefault("url.full") ?? tags?.GetValueOrDefault("http.url"),
            UriKind.Absolute, out var uri) ? uri : null;

    private static string Destination(IReadOnlyDictionary<string, string>? tags) =>
        RequestUri(tags)?.Authority ?? $"{tags?.GetValueOrDefault("server.address")}:{tags?.GetValueOrDefault("server.port")}";

    private static string Operation(string name, IReadOnlyDictionary<string, string>? tags)
    {
        var method = tags?.GetValueOrDefault("http.request.method") ?? tags?.GetValueOrDefault("http.method");
        if (method == null) return name;
        if (tags?.GetValueOrDefault("http.route") is { Length: > 0 } route) return $"{method} {route}";
        var path = tags?.GetValueOrDefault("url.path") ?? RequestUri(tags)?.AbsolutePath ?? tags?.GetValueOrDefault("http.target");
        return path?.StartsWith('/') == true ? $"{method} {EndpointNormalizer.NormalizePath(path.Split('?', '#')[0])}" : name;
    }
}
