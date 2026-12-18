// One-click interactive .NET Aspire AppHost for local development and demoing:
// starts payment-api, shop-api, and Beesharp together using Aspire's built-in OTLP collector & Telemetry API (no Docker/Jaeger needed).
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Aspire.Hosting;

var builder = DistributedApplication.CreateBuilder(args);

var lanIp = ResolveLanIp();
static string ResolveLanIp()
{
    try
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Connect("8.8.8.8", 80);
        if (socket.LocalEndPoint is IPEndPoint ep && !IPAddress.IsLoopback(ep.Address))
            return ep.Address.ToString();
    }
    catch { /* fall back to NIC scan */ }

    foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
    {
        if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            continue;
        foreach (var addr in nic.GetIPProperties().UnicastAddresses)
        {
            if (addr.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr.Address))
                return addr.Address.ToString();
        }
    }
    return "localhost";
}

var dataDirectory = Path.Combine(builder.AppHostDirectory, ".data");
var scripts = Path.Combine(dataDirectory, "scripts");
var presets = Path.Combine(dataDirectory, "presets");
var environments = Path.Combine(dataDirectory, "environments");
Directory.CreateDirectory(scripts);
Directory.CreateDirectory(presets);
Directory.CreateDirectory(environments);

// Seed default environments (Local Aspire works out of the box; the others are sample environments for UI testing).
void SeedEnv(string fileName, string json)
{
    var path = Path.Combine(environments, fileName);
    if (!File.Exists(path)) File.WriteAllText(path, json);
}

SeedEnv("local-aspire.json", """
    {
      "name": "Local Aspire",
      "variables": [
        { "key": "TraceStore.Kind", "value": "aspire" },
        { "key": "TraceStore.Url", "value": "http://localhost:18888" }
      ]
    }
    """);

SeedEnv("staging-eu.json", """
    {
      "name": "Staging EU",
      "variables": [
        { "key": "BaseUrl", "value": "https://shop.staging.eu.example.internal" },
        { "key": "Region", "value": "eu-central-1" },
        { "key": "TraceStore.Kind", "value": "jaeger" },
        { "key": "TraceStore.Url", "value": "https://jaeger.staging.eu.example.internal" }
      ]
    }
    """);

SeedEnv("production-canary.json", """
    {
      "name": "Production Canary",
      "variables": [
        { "key": "BaseUrl", "value": "https://canary.shop.example.com" },
        { "key": "Region", "value": "eu-west-1" }
      ]
    }
    """);

SeedEnv("dev-sandbox.json", """
    {
      "name": "Dev Sandbox",
      "variables": [
        { "key": "BaseUrl", "value": "https://sandbox.shop.example.internal" },
        { "key": "Tenant", "value": "demo-01" }
      ]
    }
    """);

// Point the compiled Beesharp.Host scenarios at local shop-api (http://localhost:5292)
// so pressing Play in Beesharp works immediately out of the box.
const string shopApiLocalUrl = "http://localhost:5292";

var shopApiProject = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "shop-api", "ShopApi.csproj"));
var beesharpProject = Path.GetFullPath(Path.Combine(builder.AppHostDirectory, "..", "beesharp-host", "Beesharp.Tracing.Host.csproj"));

var payment = builder.AddDotnetProject("payment-api", shopApiProject)
    .WithHttpEndpoint(port: 5293, targetPort: 5293, name: "http", isProxied: false)
    .WithExternalHttpEndpoints()
    .WithUrls(ctx =>
    {
        foreach (var u in ctx.Urls)
            u.Url = u.Url.Replace("localhost", lanIp, StringComparison.OrdinalIgnoreCase);
    })
    .WithEnvironment("ASPNETCORE_URLS", "http://0.0.0.0:5293")
    .WithEnvironment("OTEL_SERVICE_NAME", "payment-api");

var shop = builder.AddDotnetProject("shop-api", shopApiProject)
    .WithHttpEndpoint(port: 5292, targetPort: 5292, name: "http", isProxied: false)
    .WithExternalHttpEndpoints()
    .WithUrls(ctx =>
    {
        foreach (var u in ctx.Urls)
            u.Url = u.Url.Replace("localhost", lanIp, StringComparison.OrdinalIgnoreCase);
    })
    .WithEnvironment("ASPNETCORE_URLS", "http://0.0.0.0:5292")
    .WithEnvironment("PaymentUrl", payment.GetEndpoint("http"))
    .WithEnvironment("OTEL_SERVICE_NAME", "shop-api")
    .WaitFor(payment);

builder.AddDotnetProject("beesharp", beesharpProject)
    .WithHttpsEndpoint(port: 7050, targetPort: 7050, name: "https", isProxied: false)
    .WithExternalHttpEndpoints()
    .WithUrls(ctx =>
    {
        foreach (var u in ctx.Urls)
        {
            u.Url = u.Url.Replace("localhost", lanIp, StringComparison.OrdinalIgnoreCase);
            u.DisplayText = "Beesharp UI (HTTPS)";
        }
    })
    .WithEnvironment("Scripts__Directory", scripts)
    .WithEnvironment("Presets__Directory", presets)
    .WithEnvironment("Environments__Directory", environments)
    .WithEnvironment("Storage__DuckDbPath", Path.Combine(dataDirectory, "beesharp.duckdb"))
    .WithEnvironment("Plan__DefaultEnvironment", "Local Aspire")
    .WithEnvironment("ShopApiUrl", shopApiLocalUrl)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("URLS", "https://0.0.0.0:7050")
    .WithEnvironment("OTEL_SERVICE_NAME", "beesharp")
    .WithEnvironment("Tracing__TraceUrlTemplate", $"http://{lanIp}:18888/traces/detail/{{traceId}}")
    .WaitFor(shop);

builder.Build().Run();
