namespace Beesharp.Client.Traces;

/// <summary>Speed outcome of a single trace span.</summary>
public enum SpanSpeed
{
    Neutral,
    Fast,
    Slow,
    Failed
}

/// <summary>Tree metadata, collapse/expand and speed-colour helpers for the waterfall span list.</summary>
public sealed class TraceTree
{
    /// <summary>Minimum self time (ms) before a span is considered slow (matches Beesharp's 50 ms target line).</summary>
    public const double SlowMinSelfMs = 50.0;

    /// <summary>Self time (ms) above which a span is always considered slow regardless of trace share.</summary>
    public const double SlowAbsoluteSelfMs = 200.0;

    /// <summary>Fraction of trace reference duration above which a >= 50 ms span is considered slow.</summary>
    public const double SlowShareThreshold = 0.25;

    /// <summary>Fraction of trace reference duration above which a >= 50 ms span shifts toward amber.</summary>
    public const double WarmShareThreshold = 0.15;

    private readonly IReadOnlyList<TraceSpanViewDto> rows;
    private readonly int[] descendantCounts;
    private readonly bool[] hasChildren;
    private readonly SpanSpeed[] descendantWorst;
    private readonly Dictionary<string, int> indexById;

    public TraceTree(IReadOnlyList<TraceSpanViewDto> rows)
    {
        this.rows = rows;
        descendantCounts = new int[rows.Count];
        hasChildren = new bool[rows.Count];
        descendantWorst = new SpanSpeed[rows.Count];
        indexById = new Dictionary<string, int>(rows.Count, StringComparer.Ordinal);

        for (var i = 0; i < rows.Count; i++)
        {
            indexById.TryAdd(rows[i].SpanId, i);
            var depth = rows[i].Depth;
            var count = 0;
            var worst = SpanSpeed.Fast;
            for (var j = i + 1; j < rows.Count && rows[j].Depth > depth; j++)
            {
                count++;
                var speed = ClassifySpeed(rows[j]);
                if (speed > worst) worst = speed;
            }
            descendantCounts[i] = count;
            hasChildren[i] = count > 0;
            descendantWorst[i] = worst;
        }
    }

    public int ParentCount
    {
        get
        {
            var n = 0;
            for (var i = 0; i < hasChildren.Length; i++)
                if (hasChildren[i]) n++;
            return n;
        }
    }

    public bool HasChildren(string spanId)
        => indexById.TryGetValue(spanId, out var i) && hasChildren[i];

    public int DescendantCount(string spanId)
        => indexById.TryGetValue(spanId, out var i) ? descendantCounts[i] : 0;

    /// <summary>Worst speed among all descendants of <paramref name="spanId"/> (<see cref="SpanSpeed.Failed"/> &gt; <see cref="SpanSpeed.Slow"/> &gt; <see cref="SpanSpeed.Fast"/>).</summary>
    public SpanSpeed DescendantWorstSpeed(string spanId)
        => indexById.TryGetValue(spanId, out var i) ? descendantWorst[i] : SpanSpeed.Fast;

    /// <summary>Returns the visible spans after hiding descendants of collapsed parents.</summary>
    public List<TraceSpanViewDto> VisibleRows(IReadOnlySet<string> collapsed)
    {
        if (collapsed.Count == 0) return [.. rows];
        var visible = new List<TraceSpanViewDto>(rows.Count);
        var hideBelowDepth = int.MaxValue;
        for (var i = 0; i < rows.Count; i++)
        {
            var span = rows[i];
            if (span.Depth > hideBelowDepth) continue;
            hideBelowDepth = int.MaxValue;
            visible.Add(span);
            if (hasChildren[i] && collapsed.Contains(span.SpanId))
                hideBelowDepth = span.Depth;
        }
        return visible;
    }

    /// <summary>Whether every parent span in the tree is collapsed.</summary>
    public bool AreAllCollapsed(IReadOnlySet<string> collapsed)
    {
        var any = false;
        for (var i = 0; i < rows.Count; i++)
        {
            if (!hasChildren[i]) continue;
            any = true;
            if (!collapsed.Contains(rows[i].SpanId)) return false;
        }
        return any;
    }

    /// <summary>Collapses every parent span in the tree.</summary>
    public void CollapseAll(ISet<string> collapsed)
    {
        for (var i = 0; i < rows.Count; i++)
            if (hasChildren[i]) collapsed.Add(rows[i].SpanId);
    }

    /// <summary>Expands every span in the tree.</summary>
    public static void ExpandAll(ISet<string> collapsed) => collapsed.Clear();

    /// <summary>True when this span or any parent inside its subtree is currently collapsed.</summary>
    public bool HasCollapsedInSubtree(string spanId, IReadOnlySet<string> collapsed)
    {
        if (!indexById.TryGetValue(spanId, out var start) || !hasChildren[start]) return false;
        if (collapsed.Contains(spanId)) return true;
        var end = start + descendantCounts[start];
        for (var j = start + 1; j <= end; j++)
            if (hasChildren[j] && collapsed.Contains(rows[j].SpanId)) return true;
        return false;
    }

    /// <summary>Toggles all collapsible spans in the subtree of <paramref name="spanId"/> (expands all if any is collapsed, otherwise collapses all).</summary>
    public void ToggleSubtree(string spanId, ISet<string> collapsed)
    {
        if (!indexById.TryGetValue(spanId, out var start) || !hasChildren[start]) return;
        var end = start + descendantCounts[start];
        var shouldExpand = false;
        for (var j = start; j <= end; j++)
        {
            if (hasChildren[j] && collapsed.Contains(rows[j].SpanId))
            {
                shouldExpand = true;
                break;
            }
        }
        for (var j = start; j <= end; j++)
        {
            if (!hasChildren[j]) continue;
            if (shouldExpand) collapsed.Remove(rows[j].SpanId);
            else collapsed.Add(rows[j].SpanId);
        }
    }

    public static bool IsStep(TraceSpanViewDto span) =>
        span.Attributes is { } tags && (tags.ContainsKey("beesharp.step.number") || tags.ContainsKey("beesharp.step.name"));

    /// <summary>Actor and step self time includes intentional waits. Only their descendants indicate slowness.</summary>
    public static SpanSpeed ClassifySpeed(TraceSpanViewDto span)
    {
        if (span.IsError) return SpanSpeed.Failed;
        if (IsStep(span) || span.Attributes?.ContainsKey("beesharp.actor.number") == true)
            return SpanSpeed.Neutral;
        if (span.SelfMs >= SlowAbsoluteSelfMs || (span.SelfMs >= SlowMinSelfMs && span.Share >= SlowShareThreshold))
            return SpanSpeed.Slow;
        return SpanSpeed.Fast;
    }

    /// <summary>CSS colour token for a span based on its speed (fast = green, slow = amber, failed = red).</summary>
    public static string SpeedColor(TraceSpanViewDto span) => ClassifySpeed(span) switch
    {
        SpanSpeed.Neutral => "var(--muted)",
        SpanSpeed.Failed => "var(--failed)",
        SpanSpeed.Slow => "var(--slow)",
        _ => span.SelfMs >= SlowMinSelfMs && span.Share >= WarmShareThreshold ? "var(--g2)" : "var(--good)"
    };

    /// <summary>Formats all details shown in the span hover popup as plain text for the clipboard, including trace ID, parent span ID, and inherited <c>beesharp.*</c> attributes from ancestor spans.</summary>
    public static string FormatSpanText(TraceSpanViewDto span, IReadOnlyList<TraceSpanViewDto>? traceSpans = null, string? traceId = null)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("Service: ").Append(span.Service);
        if (!string.IsNullOrEmpty(span.Kind)) sb.Append(" (").Append(span.Kind).Append(')');
        sb.AppendLine();
        sb.Append("Name: ").AppendLine(span.Name);
        if (span.HttpStatus is { } status) sb.Append("HTTP: ").Append(status).AppendLine();
        if (span.IsError)
        {
            sb.Append("Error");
            if (!string.IsNullOrWhiteSpace(span.StatusMessage)) sb.Append(": ").Append(span.StatusMessage);
            sb.AppendLine();
        }
        sb.AppendLine(FormattableString.Invariant($"Start: +{span.StartOffsetMs:0.##} ms"));
        sb.AppendLine(FormattableString.Invariant($"Duration: {span.DurationMs:0.##} ms"));
        sb.AppendLine(FormattableString.Invariant($"Self: {span.SelfMs:0.##} ms"));
        sb.AppendLine(FormattableString.Invariant($"Share: {span.Share * 100:0.#}%"));
        if (!string.IsNullOrWhiteSpace(traceId)) sb.Append("TraceId: ").AppendLine(traceId);
        sb.Append("SpanId: ").AppendLine(span.SpanId);

        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        if (span.Attributes is not null)
        {
            foreach (var kv in span.Attributes)
                merged[kv.Key] = kv.Value;
        }

        string? parentSpanId = null;
        if (traceSpans is { Count: > 0 })
        {
            var idx = -1;
            for (var i = 0; i < traceSpans.Count; i++)
            {
                if (traceSpans[i].SpanId == span.SpanId) { idx = i; break; }
            }
            if (idx > 0)
            {
                var needDepth = span.Depth - 1;
                var inherited = new SortedDictionary<string, string>(StringComparer.Ordinal);
                for (var i = idx - 1; i >= 0 && needDepth >= 0; i--)
                {
                    var ancestor = traceSpans[i];
                    if (ancestor.Depth != needDepth) continue;
                    parentSpanId ??= ancestor.SpanId;
                    needDepth--;
                    if (ancestor.Attributes is null) continue;
                    foreach (var kv in ancestor.Attributes)
                    {
                        if (kv.Key.StartsWith("beesharp.", StringComparison.OrdinalIgnoreCase) && !merged.ContainsKey(kv.Key))
                            inherited.TryAdd(kv.Key, kv.Value);
                    }
                }
                foreach (var kv in inherited)
                    merged[kv.Key] = kv.Value;
            }
        }

        if (!string.IsNullOrWhiteSpace(parentSpanId))
            sb.Append("ParentSpanId: ").AppendLine(parentSpanId);

        if (merged.Count > 0)
        {
            sb.AppendLine("Attributes:");
            foreach (var kv in merged)
                sb.Append("  ").Append(kv.Key).Append(": ").AppendLine(kv.Value);
        }
        return sb.ToString().TrimEnd();
    }
}
