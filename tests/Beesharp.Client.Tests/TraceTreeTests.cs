using Beesharp.Client.Traces;
using Beesharp.Contracts;

namespace Beesharp.Client.Tests;

public class TraceTreeTests
{
    private static TraceSpanViewDto Span(
        string id,
        int depth,
        double selfMs = 10,
        double share = 0.05,
        bool isError = false) => new(
        Depth: depth,
        SpanId: id,
        Service: "svc",
        Name: id,
        Kind: "Internal",
        StartOffsetMs: 0,
        DurationMs: selfMs,
        SelfMs: selfMs,
        Share: share,
        IsError: isError,
        StatusMessage: isError ? "boom" : null,
        HttpStatus: null,
        Attributes: null);

    [Fact]
    public void Comparison_matches_repeated_children_by_parent_and_visit()
    {
        var a = Span("query", 2);
        var b = a with { SpanId = "query2" };
        var result = SpanComparison.Align(
            [Span("root", 0), Span("pay", 1), a, b, Span("refund", 1)],
            [Span("other", 0), Span("pay", 1), a, b, Span("refund", 1), a]);
        Assert.Equal(6, result.Count);
        Assert.Equal("query2", result[3].Example!.SpanId);
        Assert.Null(result[5].Original);
    }

    private static List<TraceSpanViewDto> SampleRows() =>
    [
        Span("root", 0),
        Span("a", 1),
        Span("a1", 2),
        Span("a2", 2),
        Span("b", 1),
        Span("b1", 2),
        Span("b1x", 3),
        Span("c", 1),
    ];

    [Fact]
    public void Computes_children_and_descendant_counts()
    {
        var tree = new TraceTree(SampleRows());

        Assert.Equal(4, tree.ParentCount);
        Assert.True(tree.HasChildren("root"));
        Assert.Equal(7, tree.DescendantCount("root"));
        Assert.True(tree.HasChildren("a"));
        Assert.Equal(2, tree.DescendantCount("a"));
        Assert.True(tree.HasChildren("b"));
        Assert.Equal(2, tree.DescendantCount("b"));
        Assert.True(tree.HasChildren("b1"));
        Assert.Equal(1, tree.DescendantCount("b1"));
        Assert.False(tree.HasChildren("c"));
        Assert.Equal(0, tree.DescendantCount("c"));
    }

    [Fact]
    public void VisibleRows_hides_descendants_of_collapsed_parents()
    {
        var tree = new TraceTree(SampleRows());
        var collapsed = new HashSet<string>(StringComparer.Ordinal) { "a" };

        var visible = tree.VisibleRows(collapsed);
        Assert.Equal(["root", "a", "b", "b1", "b1x", "c"], visible.Select(s => s.SpanId));

        collapsed.Add("root");
        Assert.Equal(["root"], tree.VisibleRows(collapsed).Select(s => s.SpanId));
    }

    [Fact]
    public void CollapseAll_and_ExpandAll_toggle_entire_tree()
    {
        var tree = new TraceTree(SampleRows());
        var collapsed = new HashSet<string>(StringComparer.Ordinal);

        Assert.False(tree.AreAllCollapsed(collapsed));

        tree.CollapseAll(collapsed);
        Assert.True(tree.AreAllCollapsed(collapsed));
        Assert.Equal(["root"], tree.VisibleRows(collapsed).Select(s => s.SpanId));

        // Expanding root reveals direct children while nested parents stay collapsed
        collapsed.Remove("root");
        Assert.False(tree.AreAllCollapsed(collapsed));
        Assert.Equal(["root", "a", "b", "c"], tree.VisibleRows(collapsed).Select(s => s.SpanId));

        TraceTree.ExpandAll(collapsed);
        Assert.Empty(collapsed);
        Assert.Equal(8, tree.VisibleRows(collapsed).Count);
    }

    [Fact]
    public void ToggleSubtree_collapses_and_expands_all_descendant_parents()
    {
        var tree = new TraceTree(SampleRows());
        var collapsed = new HashSet<string>(StringComparer.Ordinal);

        // Collapse subtree of "b" -> collapses both "b" and "b1"
        tree.ToggleSubtree("b", collapsed);
        Assert.Contains("b", collapsed);
        Assert.Contains("b1", collapsed);
        Assert.True(tree.HasCollapsedInSubtree("b", collapsed));
        Assert.True(tree.HasCollapsedInSubtree("root", collapsed));

        // Toggle "root" when a descendant is collapsed -> expands everything under root
        tree.ToggleSubtree("root", collapsed);
        Assert.Empty(collapsed);
        Assert.False(tree.HasCollapsedInSubtree("root", collapsed));
    }

    [Fact]
    public void Long_waits_are_neutral_but_call_and_failure_alerts_survive()
    {
        var actor = Span("actor", 0, 900, .5) with { Attributes = new Dictionary<string, string> { ["beesharp.actor.number"] = "1" } };
        var wait = Span("delay", 1, 900, .5) with { Attributes = new Dictionary<string, string> { ["beesharp.step.number"] = "1" } };
        var tree = new TraceTree([actor, wait]);

        Assert.Equal(SpanSpeed.Neutral, TraceTree.ClassifySpeed(actor));
        Assert.Equal("var(--muted)", TraceTree.SpeedColor(wait));
        Assert.Equal(SpanSpeed.Fast, tree.DescendantWorstSpeed("actor"));
        Assert.Equal(SpanSpeed.Failed, TraceTree.ClassifySpeed(wait with { IsError = true }));

        var call = Span("request", 2, 300) with { Kind = "client" };
        tree = new TraceTree([actor, wait, call]);
        Assert.Equal(SpanSpeed.Slow, tree.DescendantWorstSpeed("delay"));
        Assert.Equal(SpanSpeed.Slow, tree.DescendantWorstSpeed("actor"));
    }

    [Fact]
    public void SpeedColor_maps_fast_slow_and_failed_spans()
    {
        var fast = Span("fast", 0, selfMs: 12, share: 0.05);
        var fastHighShare = Span("tiny", 0, selfMs: 10, share: 0.90);
        var warm = Span("warm", 0, selfMs: 60, share: 0.18);
        var slowByShare = Span("slow-share", 0, selfMs: 80, share: 0.30);
        var slowByAbs = Span("slow-abs", 0, selfMs: 250, share: 0.05);
        var failed = Span("err", 0, selfMs: 2, share: 0.01, isError: true);

        Assert.Equal(SpanSpeed.Fast, TraceTree.ClassifySpeed(fast));
        Assert.Equal("var(--good)", TraceTree.SpeedColor(fast));

        Assert.Equal(SpanSpeed.Fast, TraceTree.ClassifySpeed(fastHighShare));
        Assert.Equal("var(--good)", TraceTree.SpeedColor(fastHighShare));

        Assert.Equal(SpanSpeed.Fast, TraceTree.ClassifySpeed(warm));
        Assert.Equal("var(--g2)", TraceTree.SpeedColor(warm));

        Assert.Equal(SpanSpeed.Slow, TraceTree.ClassifySpeed(slowByShare));
        Assert.Equal("var(--slow)", TraceTree.SpeedColor(slowByShare));

        Assert.Equal(SpanSpeed.Slow, TraceTree.ClassifySpeed(slowByAbs));
        Assert.Equal("var(--slow)", TraceTree.SpeedColor(slowByAbs));

        Assert.Equal(SpanSpeed.Failed, TraceTree.ClassifySpeed(failed));
        Assert.Equal("var(--failed)", TraceTree.SpeedColor(failed));
    }

    [Fact]
    public void FormatSpanText_includes_popup_fields_and_attributes()
    {
        var span = new TraceSpanViewDto(
            Depth: 2,
            SpanId: "sp-pay",
            Service: "payment-api",
            Name: "POST /charge",
            Kind: "Client",
            StartOffsetMs: 120.5,
            DurationMs: 85.25,
            SelfMs: 80,
            Share: 0.425,
            IsError: true,
            StatusMessage: "Gateway timeout",
            HttpStatus: 504,
            Attributes: new Dictionary<string, string>
            {
                ["http.request.method"] = "POST",
                ["payment.provider"] = "stripe"
            });

        var text = TraceTree.FormatSpanText(span);

        Assert.Contains("Service: payment-api (Client)", text);
        Assert.Contains("Name: POST /charge", text);
        Assert.Contains("HTTP: 504", text);
        Assert.Contains("Error: Gateway timeout", text);
        Assert.Contains("Start: +120.5 ms", text);
        Assert.Contains("Duration: 85.25 ms", text);
        Assert.Contains("Self: 80 ms", text);
        Assert.Contains("Share: 42.5%", text);
        Assert.Contains("SpanId: sp-pay", text);
        Assert.Contains("http.request.method: POST", text);
        Assert.Contains("payment.provider: stripe", text);
    }

    [Fact]
    public void FormatSpanText_inherits_beesharp_attributes_from_ancestor_spans()
    {
        var root = new TraceSpanViewDto(
            0, "sp-root", "beesharp", "Shop journey", "internal", 0, 1592.95, 0.01, 0, false, null, null,
            new Dictionary<string, string>
            {
                ["beesharp.actor.number"] = "7",
                ["beesharp.entry.number"] = "3",
                ["beesharp.outcome"] = "ok",
                ["beesharp.run.id"] = "run-20261212-214205-818",
                ["beesharp.scenario.id"] = "shop-journey",
                ["other.attr"] = "ignored"
            });
        var child = new TraceSpanViewDto(
            1, "sp-child", "shop-api", "GET /products", "server", 10, 42, 42, 0.03, false, null, 200,
            new Dictionary<string, string> { ["http.route"] = "/products" });

        var text = TraceTree.FormatSpanText(child, [root, child], "4bf92f3577b34da6a3ce929d0e0e4736");

        Assert.Contains("TraceId: 4bf92f3577b34da6a3ce929d0e0e4736", text);
        Assert.Contains("SpanId: sp-child", text);
        Assert.Contains("ParentSpanId: sp-root", text);
        Assert.Contains("http.route: /products", text);
        Assert.Contains("beesharp.actor.number: 7", text);
        Assert.Contains("beesharp.entry.number: 3", text);
        Assert.Contains("beesharp.outcome: ok", text);
        Assert.Contains("beesharp.run.id: run-20261212-214205-818", text);
        Assert.Contains("beesharp.scenario.id: shop-journey", text);
        Assert.DoesNotContain("other.attr", text);
    }

    [Fact]
    public void DescendantWorstSpeed_propagates_slow_and_failed_to_ancestors()
    {
        var tree = new TraceTree(
        [
            Span("root", 0, selfMs: 1),
            Span("fast-branch", 1, selfMs: 5),
            Span("fast-leaf", 2, selfMs: 10),
            Span("slow-branch", 1, selfMs: 5),
            Span("slow-leaf", 2, selfMs: 250, share: 0.4),
            Span("fail-branch", 1, selfMs: 5),
            Span("fail-leaf", 2, selfMs: 2, isError: true),
        ]);

        Assert.Equal(SpanSpeed.Failed, tree.DescendantWorstSpeed("root"));
        Assert.Equal(SpanSpeed.Fast, tree.DescendantWorstSpeed("fast-branch"));
        Assert.Equal(SpanSpeed.Slow, tree.DescendantWorstSpeed("slow-branch"));
        Assert.Equal(SpanSpeed.Failed, tree.DescendantWorstSpeed("fail-branch"));
        Assert.Equal(SpanSpeed.Fast, tree.DescendantWorstSpeed("slow-leaf"));
    }
}
