using Beesharp.Services.TraceStore;
using Beesharp;
using Beesharp.Tracing.Host.Scenarios;

var builder = BeesharpApp.CreateBuilder(args);

// The tracing AppHost exposes Aspire Dashboard (or Jaeger) for on-demand trace inspection.
if (builder.Configuration["Tracing:TraceUrlTemplate"] is { } template &&
    Uri.TryCreate(template, UriKind.Absolute, out var traceUrl))
{
    if (traceUrl.Port == 18888)
        builder.Services.AddSingleton<ITraceStore>(_ => new AspireTraceStore(new(TraceStoreKinds.Aspire, "http://localhost:18888")));
    else if (traceUrl.Port == 16687)
        builder.Services.AddSingleton<ITraceStore>(_ => new JaegerTraceStore(new(TraceStoreKinds.Jaeger, "http://localhost:16687")));
}

var shopApiUrl = builder.Configuration["ShopApiUrl"] ?? "http://localhost:5292";

// Compiled C# 15 union step-machine scenarios (inspectable read-only in /editor via Portable PDBs).
builder.AddScenario<CatalogBrowseScenario>();
builder.AddScenario<FullCheckoutScenario>();
builder.AddScenario<ShopJourneyScenario>();
builder.AddScenario<ReturnsRefundScenario>();

// Strongly typed default preset — pre-loaded in the UI so pressing Play starts immediately.
builder.AddPreset("Shop full mix", plan => plan
    .Duration(TimeSpan.FromMinutes(2))
    .MaxConcurrency(60)
    .Timeout(TimeSpan.FromSeconds(30))
    .Add<CatalogBrowseScenario>(
        new CatalogBrowseParams(BaseUrl: shopApiUrl, Query: "honey", Products: 3),
        ratePerMinute: 90,
        label: "Catalog browse")
    .Add<FullCheckoutScenario>(
        new FullCheckoutParams(BaseUrl: shopApiUrl, Items: 2, CouponCode: "HONEY10"),
        ratePerMinute: 45,
        label: "Full checkout")
    .AddBurst<ShopJourneyScenario>(
        new ShopJourneyParams(BaseUrl: shopApiUrl, Products: 3),
        beesPerBurst: 8,
        burstsPerMinute: 4,
        label: "Shop journey")
    .Add<ReturnsRefundScenario>(
        new ReturnsRefundParams(BaseUrl: shopApiUrl, ProductId: 2),
        ratePerMinute: 20,
        label: "Returns & refund"))
    .AsDefault();

builder.AddPreset("Quick smoke", plan => plan
    .Duration(TimeSpan.FromSeconds(30))
    .MaxConcurrency(20)
    .Timeout(TimeSpan.FromSeconds(15))
    .Add<CatalogBrowseScenario>(
        new CatalogBrowseParams(BaseUrl: shopApiUrl, Query: "bee", Products: 2),
        ratePerMinute: 30,
        label: "Catalog browse")
    .Add<FullCheckoutScenario>(
        new FullCheckoutParams(BaseUrl: shopApiUrl, Items: 1, CouponCode: "SMOKE"),
        ratePerMinute: 15,
        label: "Full checkout"));

builder.AddPreset("Checkout spike", plan => plan
    .Duration(TimeSpan.FromMinutes(1))
    .MaxConcurrency(80)
    .Timeout(TimeSpan.FromSeconds(30))
    .AddBurst<FullCheckoutScenario>(
        new FullCheckoutParams(BaseUrl: shopApiUrl, Items: 3, CouponCode: "FLASH20"),
        beesPerBurst: 12,
        burstsPerMinute: 4,
        label: "Checkout burst")
    .AddBurst<ShopJourneyScenario>(
        new ShopJourneyParams(BaseUrl: shopApiUrl, Products: 4),
        beesPerBurst: 10,
        burstsPerMinute: 3,
        label: "Shopper wave"));

builder.AddPreset("Catalog soak", plan => plan
    .Duration(TimeSpan.FromMinutes(10))
    .MaxConcurrency(50)
    .Timeout(TimeSpan.FromSeconds(30))
    .Add<CatalogBrowseScenario>(
        new CatalogBrowseParams(BaseUrl: shopApiUrl, Query: "nectar", Products: 5),
        ratePerMinute: 120,
        label: "Catalog browse")
    .Add<ReturnsRefundScenario>(
        new ReturnsRefundParams(BaseUrl: shopApiUrl, ProductId: 1),
        ratePerMinute: 10,
        label: "Returns & refund"));

await builder.Build().RunAsync();
