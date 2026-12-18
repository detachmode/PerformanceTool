using Beesharp.Services.Scenarios;

namespace Beesharp.Contracts;

/// <summary>Scopes for comparing a trace span with other examples in the same run (brain 0101).</summary>
public static class TraceCompareScopes
{
    /// <summary>Only the same scenario entry, step, enclosing call and call-tree path (default).</summary>
    public const string Step = "step";

    /// <summary>Any step in the same scenario entry (and same enclosing endpoint for downstream spans).</summary>
    public const string Scenario = "scenario";

    /// <summary>All matching spans or calls across the whole run.</summary>
    public const string Run = "run";

    /// <summary>Normalizes a scope string to <see cref="Step"/>, <see cref="Scenario"/>, or <see cref="Run"/>.</summary>
    public static string Normalize(string? scope) => scope?.Trim().ToLowerInvariant() switch
    {
        Scenario => Scenario,
        Run => Run,
        _ => Step,
    };
}

/// <summary>A saved example of an endpoint call or downstream span. Sequence is zero-based.</summary>
public sealed record TraceExample(int Sequence, string SpanId, double DurationMs);

/// <summary>Nearest-rank duration and the closest inspectable example, if one was captured.</summary>
public sealed record TracePercentile(int Rank, double DurationMs, TraceExample? Example);

/// <summary>The population and examples used by the span inspector.</summary>
public sealed record TracePercentiles(
    string Endpoint,
    bool SavedSpansOnly,
    int Count,
    bool FailuresOnly,
    IReadOnlyList<TracePercentile> Points,
    string Scope = TraceCompareScopes.Step,
    int? Entry = null,
    int? Step = null,
    string? ParentEndpoint = null)
{
    /// <summary>Maximum span count shared by percentile links and the waterfall.</summary>
    public const int ViewLimit = 500;

    private readonly record struct Sample(double Duration, bool Failed, string? Trace, string? Span);
    private readonly record struct TagContext(int? Entry, int? Step);

    /// <summary>Use recorded call durations when the span belongs to a call. Otherwise compare the same downstream operation within the requested scope.</summary>
    public static TracePercentiles? Build(string traceId, string spanId, IReadOnlyList<CallFact> calls,
        IReadOnlyList<TraceSpanDto> spans, IReadOnlyList<TraceFetchDto> fetches, string? scope = null)
    {
        var activeScope = TraceCompareScopes.Normalize(scope);
        var spansByKey = new Dictionary<(string Trace, string Span), TraceSpanDto>();
        foreach (var s in spans) spansByKey.TryAdd((s.TraceId, s.SpanId), s);
        if (!spansByKey.TryGetValue((traceId, spanId), out var selected)) return null;

        var callsBySpan = new Dictionary<(string Trace, string Span), CallFact>();
        foreach (var c in calls)
            if (!string.IsNullOrEmpty(c.TraceId) && !string.IsNullOrEmpty(c.SpanId))
                callsBySpan.TryAdd((c.TraceId, c.SpanId), c);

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

        var map = calls.Count > 0 ? EndpointGrouper.BuildMap(calls.Select(c => (c.NormalizedEndpoint, c.Host))) : null;

        CallFact? ResolveOwnerCall(string tId, string sId)
        {
            if (callsBySpan.Count == 0) return null;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var cur = sId;
            while (!string.IsNullOrEmpty(cur) && visited.Add(cur))
            {
                if (callsBySpan.TryGetValue((tId, cur), out var c)) return c;
                if (!spansByKey.TryGetValue((tId, cur), out var s) || string.IsNullOrEmpty(s.ParentSpanId)) break;
                if (callsBySpan.TryGetValue((tId, s.ParentSpanId), out var pc)) return pc;
                cur = s.ParentSpanId;
            }
            return null;
        }

        TagContext ResolveTagContext(string tId, string sId)
        {
            int? entryTag = null, stepTag = null;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            var cur = sId;
            while (!string.IsNullOrEmpty(cur) && visited.Add(cur) && spansByKey.TryGetValue((tId, cur), out var s))
            {
                if (stepTag is null && s.Attributes?.TryGetValue("beesharp.step.number", out var stRaw) == true && int.TryParse(stRaw, out var st) && st >= 1)
                    stepTag = st - 1;
                if (entryTag is null && s.Attributes?.TryGetValue("beesharp.entry.number", out var enRaw) == true && int.TryParse(enRaw, out var en) && en >= 1)
                    entryTag = en - 1;
                if (entryTag is not null && stepTag is not null) break;
                if (string.IsNullOrEmpty(s.ParentSpanId)) break;
                cur = s.ParentSpanId;
            }
            return new(entryTag, stepTag);
        }

        string ResolvePathFromCall(string tId, string sId, string? ownerSpanId)
        {
            var parts = new List<string>();
            var visited = new HashSet<string>(StringComparer.Ordinal) { sId };
            if (!spansByKey.TryGetValue((tId, sId), out var start)) return "";
            var cur = start.ParentSpanId;
            while (!string.IsNullOrEmpty(cur) && !string.Equals(cur, ownerSpanId, StringComparison.Ordinal) && visited.Add(cur))
            {
                if (!spansByKey.TryGetValue((tId, cur), out var ancestor)) break;
                if (ancestor.Attributes?.ContainsKey("beesharp.actor.number") == true || ancestor.Attributes?.ContainsKey("beesharp.step.number") == true)
                    break;
                parts.Add($"{ancestor.Service}|{ancestor.Kind}|{Operation(ancestor.Name, ancestor.Attributes)}|{Destination(ancestor.Attributes)}");
                cur = ancestor.ParentSpanId;
            }
            parts.Reverse();
            return string.Join(" > ", parts);
        }

        string endpoint;
        List<Sample> samples;
        int? scopeEntry;
        int? scopeStep;
        string? parentEndpoint = null;

        var isDirectCall = callsBySpan.TryGetValue((traceId, spanId), out var call);
        var downstream = !isDirectCall;
        if (!downstream)
        {
            endpoint = CallAnalytics.CanonicalOf(map!, call);
            scopeEntry = call.Entry;
            scopeStep = call.Step;
            samples = calls.Where(c =>
                    StringComparer.OrdinalIgnoreCase.Equals(CallAnalytics.CanonicalOf(map!, c), endpoint)
                    && (activeScope == TraceCompareScopes.Run
                        || (activeScope == TraceCompareScopes.Scenario && c.Entry == call.Entry)
                        || (activeScope == TraceCompareScopes.Step && c.Entry == call.Entry && c.Step == call.Step)))
                .Select(c => new Sample(c.DurationMs, c.Error != null, c.TraceId, c.SpanId)).ToList();
        }
        else
        {
            endpoint = Operation(selected.Name, selected.Attributes);
            var destination = Destination(selected.Attributes);
            var owner = ResolveOwnerCall(traceId, spanId);
            var tagCtx = owner is null ? ResolveTagContext(traceId, spanId) : new TagContext(owner.Value.Entry, owner.Value.Step);
            scopeEntry = tagCtx.Entry;
            scopeStep = tagCtx.Step;
            parentEndpoint = owner is { } oc ? CallAnalytics.CanonicalOf(map!, oc) : null;
            var selectedPath = ResolvePathFromCall(traceId, spanId, owner?.SpanId);

            samples = spans.Where(s =>
                {
                    if (s.Service != selected.Service || s.Kind != selected.Kind
                        || Operation(s.Name, s.Attributes) != endpoint
                        || Destination(s.Attributes) != destination)
                        return false;
                    if (activeScope == TraceCompareScopes.Run) return true;

                    if (owner is { } selectedOwner)
                    {
                        var candidateOwner = ResolveOwnerCall(s.TraceId, s.SpanId);
                        if (candidateOwner is not { } co) return false;
                        if (co.Entry != selectedOwner.Entry) return false;
                        if (!StringComparer.OrdinalIgnoreCase.Equals(CallAnalytics.CanonicalOf(map!, co), parentEndpoint)) return false;
                        if (activeScope == TraceCompareScopes.Step)
                        {
                            if (co.Step != selectedOwner.Step) return false;
                            if (!string.Equals(ResolvePathFromCall(s.TraceId, s.SpanId, co.SpanId), selectedPath, StringComparison.Ordinal)) return false;
                        }
                        return true;
                    }

                    if (tagCtx.Entry is not null || tagCtx.Step is not null)
                    {
                        var candCtx = ResolveTagContext(s.TraceId, s.SpanId);
                        if (tagCtx.Entry is not null && candCtx.Entry != tagCtx.Entry) return false;
                        if (activeScope == TraceCompareScopes.Step && tagCtx.Step is not null && candCtx.Step != tagCtx.Step) return false;
                    }
                    return true;
                })
                .Select(s => new Sample(s.DurationMs, s.IsError, s.TraceId, s.SpanId)).ToList();
        }

        // Match the Calls page's successful-call baseline and all-failed fallback.
        var failuresOnly = samples.Count > 0 && samples.All(s => s.Failed);
        if (!failuresOnly) samples.RemoveAll(s => s.Failed);
        samples.Sort((a, b) => a.Duration.CompareTo(b.Duration));
        var examples = samples.Where(s => s.Trace != null && s.Span != null && visible.Contains((s.Trace, s.Span)))
            .Select(s => new TraceExample(sequences[s.Trace!], s.Span!, s.Duration)).ToList();

        TracePercentile Point(int rank)
        {
            if (samples.Count == 0) return new(rank, 0, null);
            var duration = samples[(int)Math.Ceiling(rank / 100d * samples.Count) - 1].Duration;
            var nearest = examples.MinBy(e => (Math.Abs(e.DurationMs - duration), e.Sequence, e.SpanId));
            return new(rank, duration, nearest);
        }
        return new(endpoint, downstream, samples.Count, failuresOnly, [Point(50), Point(95), Point(99)],
            activeScope, scopeEntry, scopeStep, parentEndpoint);
    }

    /// <summary>Show the same route used for comparison, omitting URL query data.</summary>
    public static string Operation(TraceSpanViewDto span) => Operation(span.Name, span.Attributes);

    /// <summary>Destination authority or host:port used to disambiguate client/downstream spans; empty when absent.</summary>
    public static string Destination(TraceSpanViewDto span) => Destination(span.Attributes);

    private static Uri? RequestUri(IReadOnlyDictionary<string, string>? tags) =>
        Uri.TryCreate(tags?.GetValueOrDefault("url.full") ?? tags?.GetValueOrDefault("http.url"),
            UriKind.Absolute, out var uri) ? uri : null;

    /// <summary>Destination authority or host:port used to disambiguate client/downstream spans; empty when absent.</summary>
    public static string Destination(IReadOnlyDictionary<string, string>? tags)
    {
        if (RequestUri(tags)?.Authority is { Length: > 0 } authority) return authority;
        var host = tags?.GetValueOrDefault("server.address");
        var port = tags?.GetValueOrDefault("server.port");
        if (string.IsNullOrEmpty(host) && string.IsNullOrEmpty(port)) return "";
        return string.IsNullOrEmpty(port) ? host! : $"{host}:{port}";
    }

    /// <summary>Normalized operation name (HTTP method + route/path without query, or raw span name).</summary>
    public static string Operation(string name, IReadOnlyDictionary<string, string>? tags)
    {
        var method = tags?.GetValueOrDefault("http.request.method") ?? tags?.GetValueOrDefault("http.method");
        if (method == null) return name;
        if (tags?.GetValueOrDefault("http.route") is { Length: > 0 } route) return $"{method} {route}";
        var path = tags?.GetValueOrDefault("url.path") ?? RequestUri(tags)?.AbsolutePath ?? tags?.GetValueOrDefault("http.target");
        return path?.StartsWith('/') == true ? $"{method} {EndpointNormalizer.NormalizePath(path.Split('?', '#')[0])}" : name;
    }
}
