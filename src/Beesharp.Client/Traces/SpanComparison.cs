namespace Beesharp.Client.Traces;

public sealed record SpanComparison(TracePercentiles Distribution, int OriginalBee, string OriginalTraceId, string? OriginalBranch,
    IReadOnlyList<TraceSpanViewDto> Original, TracePercentile? Target = null)
{
    public sealed record Row(TraceSpanViewDto? Original, TraceSpanViewDto? Example);

    public static List<TraceSpanViewDto> Branch(IReadOnlyList<TraceSpanViewDto> spans, TraceSpanViewDto root) =>
        [root, .. spans.SkipWhile(s => s.SpanId != root.SpanId).Skip(1).TakeWhile(s => s.Depth > root.Depth)];

    // Compare siblings in visit order within the same parent. A missing operation must
    // not shift the rest of the tree or match a similarly named span in another branch.
    public static IReadOnlyList<Row> Align(IReadOnlyList<TraceSpanViewDto> original, IReadOnlyList<TraceSpanViewDto> example)
    {
        var rows = original.Select(s => new Row(s, null)).ToList();
        if (original.Count == 0 || example.Count == 0) return rows;
        rows[0] = new(original[0], example[0]);
        var children = new Dictionary<(int Parent, string Service, string? Kind, string Name, string Destination), Queue<int>>();
        var parents = new Dictionary<int, int> { [original[0].Depth] = 0 };
        for (var i = 1; i < original.Count; i++)
        {
            var s = original[i];
            var key = (parents[s.Depth - 1], s.Service, s.Kind, TracePercentiles.Operation(s), TracePercentiles.Destination(s));
            if (!children.TryGetValue(key, out var visits)) children[key] = visits = new();
            visits.Enqueue(i);
            parents[s.Depth] = i;
        }
        parents.Clear();
        parents[example[0].Depth] = 0;
        foreach (var s in example.Skip(1))
        {
            var key = (parents[s.Depth - 1], s.Service, s.Kind, TracePercentiles.Operation(s), TracePercentiles.Destination(s));
            if (children.TryGetValue(key, out var visits) && visits.TryDequeue(out var i))
            {
                rows[i] = new(original[i], s);
                parents[s.Depth] = i;
            }
            else
            {
                rows.Add(new(null, s));
                parents[s.Depth] = -1;
            }
        }
        return rows;
    }
}
