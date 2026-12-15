using System.ComponentModel.DataAnnotations;
using Beesharp.Client.Overview;
using Beesharp.Services.Scenarios.Spec;

namespace Beesharp.Client.Tests;

public class CardParametersTests
{
    public sealed class Timing
    {
        public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(250);
        [HideOnCard] public int Attempts { get; set; } = 2;
        [Secret] public string Token { get; set; } = "";
    }

    public sealed class Parameters
    {
        [Display(GroupName = "Search")] public string Query { get; set; } = "Honey";
        public Timing Primary { get; set; } = new();
        [Display(GroupName = "Search")] public bool Exact { get; set; } = true;
        [HideOnCard] public Timing Fallback { get; set; } = new();
        [Advanced] public bool Debug { get; set; }
        [HideOnCard, Display(GroupName = "Internal")] public int Seed { get; set; }
    }

    [Fact]
    public void Remote_card_counts_hidden_leaves_and_preserves_groups_and_masking()
    {
        var spec = ParameterSpec.For(typeof(Parameters));
        var remote = ParameterSpec.FromJsonSchema(spec.ToJsonSchema());
        var values = spec.DefaultJson();
        values["primary"]!["token"] = "private";
        var card = new CardParameters(remote, values, inspect: false);
        Assert.Equal(6, card.Hidden);
        Assert.Equal(["Search", "Query", "Exact", "Primary", "Delay", "Token"], card.Lines.Select(l => l.Label));
        Assert.Equal([0, 1, 1, 0, 1, 1], card.Lines.Select(l => l.Depth));
        Assert.Equal("250 ms", card.Lines[4].Value);
        Assert.Equal("••••", card.Lines[5].Value);

        var full = new CardParameters(remote, values, inspect: true);
        Assert.Equal(0, full.Hidden);
        Assert.Equal(10, full.Lines.Count(l => !l.Heading));
        Assert.DoesNotContain(full.Lines, l => l.Value.Contains("private"));
    }
}
