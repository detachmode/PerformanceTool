// A self-contained scenario with nested settings and a named section.
public enum SortOrder { Popular, Newest, Price }

public class BrowseTiming
{
    [Description("Wait for the simulated search results to appear.")]
    public TimeSpan Search { get; set; } = TimeSpan.FromMilliseconds(120);

    [Description("Pause between successive product visits.")]
    public TimeSpan BetweenItems { get; set; } = TimeSpan.FromMilliseconds(250);
}

public class Diagnostics
{
    [Description("Write one log entry per product visit.")]
    public bool LogItems { get; set; } = true;

    [Description("Start each product log entry with this text.")]
    public string Prefix { get; set; } = "Catalog";
}

public class BrowseParameters
{
    [Description("Search term each bee writes to the log.")]
    public string Query { get; set; } = "Honey";

    [Description("Set how quickly each bee browses the catalog.")]
    public BrowseTiming Timing { get; set; } = new();

    [Display(GroupName = "Results")]
    [Description("Choose the sort order recorded in the search log.")]
    public SortOrder SortBy { get; set; } = SortOrder.Popular;

    [Display(GroupName = "Results"), Range(1, 10)]
    [Description("Number of products each bee opens after searching.")]
    public int OpenItems { get; set; } = 3;

    [HideOnCard]
    [Description("Customize the messages for individual products.")]
    public Diagnostics Logging { get; set; } = new();

    [HideOnCard]
    [Description("Write a final message after the last product opens.")]
    public bool LogCompletion { get; set; } = true;
}

Scenario.Define<BrowseParameters>("Catalog browse", async (p, ctx) =>
{
    ctx.Log($"Search for {p.Query}, sorted by {p.SortBy}");
    await Task.Delay(p.Timing.Search, ctx.CancellationToken);
    for (var item = 1; item <= p.OpenItems; item++)
    {
        if (item > 1) await Task.Delay(p.Timing.BetweenItems, ctx.CancellationToken);
        if (p.Logging.LogItems) ctx.Log($"{p.Logging.Prefix}: opened item {item}");
    }
    if (p.LogCompletion) ctx.Log("Finished browsing");
})
.WithId("catalog-browse")
.WithDescription("""
    Simulate a **catalog search** followed by visits to individual product pages.
    Adjust the search delay and the pause between items to model browsing speed.

    The simulation runs locally without a shop API. Expand **Logging** to customize the messages for each visit.
    """);
