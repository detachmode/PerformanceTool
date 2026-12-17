using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.JSInterop;
using Beesharp.Client;
using Beesharp.Services.Scenarios;
using Beesharp.Services.Scenarios.BuiltIn;
using Beesharp.Client.Assistant;
using Beesharp.Client.Calls;
using Beesharp.Client.Data;
using Beesharp.Client.Layout;
using Beesharp.Client.Logs;
using Beesharp.Client.Overview;
using Beesharp.Client.Editor;
using Beesharp.Client.Environments;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddSingleton(sp => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddSingleton<ScenarioCatalog>();
builder.Services.AddSingleton<CallsLinks>();
builder.Services.AddSingleton<LogsLinks>();
builder.Services.AddSingleton<OverviewEditMemory>();
builder.Services.AddSingleton<ViewSettings>();
builder.Services.AddSingleton<PhoneState>();
builder.Services.AddSingleton<EnvironmentsPopupState>();
builder.Services.AddSingleton<ScriptApiClient>();
builder.Services.AddSingleton<Beesharp.Client.Assistant.AssistantClient>();
builder.Services.AddSingleton<Beesharp.Client.Assistant.AssistantState>();

// Scenarios: add yours here (see docs/brain/0003-code-defined-scenarios.md).
builder.Services.AddScenario<HttpGetScenario>();
builder.Services.AddScenario<HttpPostJsonScenario>();
builder.Services.AddScenario<CustomRequestScenario>();
builder.Services.AddScenario<UserJourneyScenario>();

// Data source (brain 0015, 0040): default comes from wwwroot/appsettings.json ("Fake" or "Api"),
// and the user can toggle Fake <-> Live mode at runtime from the top bar.
var initialFake = !string.Equals(builder.Configuration["DataSource"], "Api", StringComparison.OrdinalIgnoreCase);
builder.Services.AddSingleton(sp => new DataModeState(sp.GetRequiredService<IJSRuntime>(), initialFake));

// Debug: "?burst=100" makes the bursts of the seeded run that big (brain 0044). "?stepcount=1,8,24" adds one entry per number with that many steps (brain 0056). "?simulate=3h" (or 90m, 600s) pre-generates a run that long, to test the UI at scale (brain 0021).
// Lazy so starting in Live mode never builds or simulates fake data unless the user switches to Fake mode.
builder.Services.AddSingleton(sp => new Lazy<FakeRunSource>(() => new FakeRunSource(
    sp.GetRequiredService<ScenarioCatalog>(),
    SimulateSeconds(sp.GetRequiredService<NavigationManager>().Uri), null,
    BurstBees(sp.GetRequiredService<NavigationManager>().Uri),
    StepCounts(sp.GetRequiredService<NavigationManager>().Uri))));
builder.Services.AddSingleton<FakeEnvironmentSource>();
builder.Services.AddSingleton<ApiEnvironmentSource>();
builder.Services.AddSingleton<ApiRunSource>();
builder.Services.AddSingleton<WorkspaceFilter>();

builder.Services.AddSingleton<IRunSource>(sp => new SwitchableRunSource(
    sp.GetRequiredService<DataModeState>(),
    sp.GetRequiredService<Lazy<FakeRunSource>>(),
    sp.GetRequiredService<ApiRunSource>(),
    sp.GetRequiredService<ScriptApiClient>()));
builder.Services.AddSingleton<IEnvironmentSource, SwitchableEnvironmentSource>();

var host = builder.Build();

// Fail fast: building the catalog builds every scenario's parameter spec, which throws for unsupported types (brain 0007).
host.Services.GetRequiredService<ScenarioCatalog>();
// Load saved Live/Fake preference before the first render so Live mode never flashes Fake data.
await host.Services.GetRequiredService<DataModeState>().LoadAsync();

await host.RunAsync();

static double SimulateSeconds(string uri)
{
    var m = Regex.Match(uri, @"[?&]simulate=(\d+)([smh])");
    if (!m.Success) return 0;
    return double.Parse(m.Groups[1].Value) * m.Groups[2].Value switch { "h" => 3600, "m" => 60, _ => 1 };
}

static int BurstBees(string uri)
{
    var m = Regex.Match(uri, @"[?&]burst=(\d+)");
    return m.Success ? Math.Clamp(int.Parse(m.Groups[1].Value), 1, 1000) : 0;
}

static int[] StepCounts(string uri)
{
    var m = Regex.Match(uri, @"[?&]stepcount=([\d,]+)");
    return m.Success ? m.Groups[1].Value.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray() : [];
}
