// Aspire app model of the tracing example (brain 0063): Beesharp, shop-api and payment-api (the same project twice),
// started as processes. Settings (all optional, pass as `--E2E:Name=value` or environment `E2E__Name`):
//   E2E:OtlpEndpoint   where all three send their spans (OTLP http/protobuf). Without it Aspire's dashboard receives them.
//   E2E:DataDirectory  Beesharp's scripts, presets, environments and run storage live here (default: a fresh temp folder).
using System.Text.Json;
using System.Text.Json.Nodes;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;

// Interactive runs show the Aspire dashboard without a login token or HTTPS requirement.
// Automated tests disable the dashboard anyway.
Environment.SetEnvironmentVariable("ASPIRE_ALLOW_UNSECURED_TRANSPORT", "true");
Environment.SetEnvironmentVariable("DOTNET_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS", "true");
Environment.SetEnvironmentVariable("ASPIRE_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS", "true");

var builder = DistributedApplication.CreateBuilder(args);

var otlpEndpoint = builder.Configuration["E2E:OtlpEndpoint"];
var dataDirectory = builder.Configuration["E2E:DataDirectory"]
    ?? Path.Combine(Path.GetTempPath(), "beesharp-tracing-" + Guid.NewGuid().ToString("N")[..8]);

// Beesharp gets the example's own scenario and preset, copied next to its run storage so nothing in the repo is touched.
var exampleDirectory = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "examples", "tracing", "beesharp"));
var scripts = Path.Combine(dataDirectory, "scripts");
var presets = Path.Combine(dataDirectory, "presets");
var environments = Path.Combine(dataDirectory, "environments");
Directory.CreateDirectory(scripts);
Directory.CreateDirectory(presets);
Directory.CreateDirectory(environments);
foreach (var file in Directory.EnumerateFiles(exampleDirectory, "*.cs"))
    File.Copy(file, Path.Combine(scripts, Path.GetFileName(file)), overwrite: true);
foreach (var file in Directory.EnumerateFiles(exampleDirectory, "*.json"))
{
    // The presets target the compose hostname; in Aspire the shop-api port is dynamic, so use the environment placeholder.
    var json = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
    if (json?["plan"]?["scenarios"] is JsonArray scenarios)
    {
        foreach (var scenario in scenarios.OfType<JsonObject>())
        {
            if (scenario["parameters"] is not JsonObject parameters)
            {
                parameters = new JsonObject();
                scenario["parameters"] = parameters;
            }
            parameters["baseUrl"] = "{{BaseUrl}}";
        }
    }
    File.WriteAllText(Path.Combine(presets, Path.GetFileName(file)),
        json?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? File.ReadAllText(file));
}

var shopApiProject = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "examples", "tracing", "shop-api", "ShopApi.csproj"));
var beesharpProject = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "..", "src", "Beesharp", "Beesharp.csproj"));

// A service under test with plain OpenTelemetry; the same code runs as shop-api and as payment-api (like in compose.yaml).
IResourceBuilder<DotnetProjectResource> Traced(IResourceBuilder<DotnetProjectResource> project, string serviceName)
{
    project = project.WithHttpEndpoint(name: "http");
    if (otlpEndpoint is not null)
        project = project
            .WithEnvironment("OTEL_SERVICE_NAME", serviceName)
            .WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", otlpEndpoint)
            .WithEnvironment("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf"); // the .NET SDK defaults to gRPC
    return project;
}

var payment = Traced(builder.AddDotnetProject("payment-api", shopApiProject, o => o.ExcludeLaunchProfile = true), "payment-api");

var shop = Traced(builder.AddDotnetProject("shop-api", shopApiProject, o => o.ExcludeLaunchProfile = true), "shop-api")
    .WithEnvironment("PaymentUrl", payment.GetEndpoint("http"))
    .WaitFor(payment);

var beesharp = builder.AddDotnetProject("beesharp", beesharpProject, o => o.ExcludeLaunchProfile = true)
    .WithHttpEndpoint(name: "http")
    .WithEnvironment("Scripts__Directory", scripts)
    .WithEnvironment("Presets__Directory", presets)
    .WithEnvironment("Environments__Directory", environments)
    .WithEnvironment("Plan__DefaultEnvironment", "Aspire")
    .WithEnvironment("Storage__DuckDbPath", Path.Combine(dataDirectory, "beesharp.duckdb"))
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    // appsettings.json's "Urls" (http and https) beats ASPNETCORE_URLS, which is where Aspire puts the port it picked. The
    // un-prefixed URLS is an app setting like "Urls" and wins over it (the Dockerfile does the same).
    .WithEnvironment(context => context.EnvironmentVariables["URLS"] = context.EnvironmentVariables["ASPNETCORE_URLS"]);
if (otlpEndpoint is not null)
    beesharp
        .WithEnvironment("OTEL_SERVICE_NAME", "beesharp")
        .WithEnvironment("OTEL_EXPORTER_OTLP_ENDPOINT", otlpEndpoint)
        .WithEnvironment("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf"); // Beesharp's default, but Aspire sets grpc for every project

// The presets contain {{BaseUrl}}; write an environment with the port Aspire allocated for shop-api
// before Beesharp starts and reads its environments/presets.
var shopEndpoint = shop.GetEndpoint("http");
beesharp.OnBeforeResourceStarted(async (_, _, cancellationToken) =>
{
    var shopUrl = await shopEndpoint.GetValueAsync(cancellationToken)
        ?? throw new InvalidOperationException("shop-api did not get an HTTP endpoint.");
    var environment = new { name = "Aspire", variables = new[] { new { key = "BaseUrl", value = shopUrl } } };
    await File.WriteAllTextAsync(Path.Combine(environments, "aspire.json"), JsonSerializer.Serialize(environment), cancellationToken);
});

builder.Build().Run();
