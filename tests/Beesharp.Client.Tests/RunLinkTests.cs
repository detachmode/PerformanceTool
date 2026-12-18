using Beesharp.Client.Runs;

namespace Beesharp.Client.Tests;

public sealed class RunLinkTests
{
    [Theory]
    [InlineData("overview", "runs/r1")]
    [InlineData("scenario/2?show=failed", "runs/r1/scenario/2?show=failed")]
    [InlineData("scenario/2?bee=42&beeTab=calls&sheet=1", "runs/r1/scenario/2/bee/42?beeTab=calls&sheet=1")]
    [InlineData("logs?level=error&open=2", "runs/r1/logs?level=error&open=2")]
    [InlineData("calls?run=r1&scenario=2&call=4.2.0.10", "runs/r1/calls?scenario=2&call=4.2.0.10")]
    [InlineData("environment", "runs/r1/environment")]
    [InlineData("traces?run=r1&bee=2", "runs/r1/traces?bee=2")]
    [InlineData("traces?run=r1&traceId=abcdef0123456789abcdef0123456789&branch=aaa&span=bbb",
        "runs/r1/traces/abcdef0123456789abcdef0123456789?branch=aaa&span=bbb")]
    public void Share_and_reopen(string page, string expected)
    {
        Assert.Equal(expected, RunLink.Share("r1", page));
        var link = new Uri("https://example.test/" + expected);
        var path = link.AbsolutePath["/runs/r1".Length..];
        var opened = RunLink.Resolve("r1", path, link.Query);
        Assert.NotNull(opened);
        Assert.Equal(expected, RunLink.Share("other", opened));
    }

    [Fact]
    public void Path_wins_over_conflicting_query_and_preserves_filters()
    {
        var opened = RunLink.Resolve("past", "scenario/3/bee/20", "?run=other&bee=4&show=slow");
        Assert.NotNull(opened);
        Assert.Equal("runs/past/scenario/3/bee/20?show=slow", RunLink.Share("live", opened));
    }

    [Theory]
    [InlineData("scenario/0")]
    [InlineData("scenario/1/bee/-1")]
    [InlineData("traces/bad")]
    [InlineData("plans/edit")]
    [InlineData("https://example.org")]
    public void Reject_unknown_destinations(string path) => Assert.Null(RunLink.Resolve("past", path, ""));

    [Fact]
    public void No_share_without_run_or_for_unrelated_pages()
    {
        Assert.Null(RunLink.Share("", "overview"));
        Assert.Null(RunLink.Share("past", "settings"));
        Assert.Null(RunLink.Resolve("..", "logs", ""));
    }
}
