using System.Net;
using System.Text;
using Beesharp.Services.TraceStore;

namespace Beesharp.TraceStore.Tests;

public sealed class AspireTraceStoreTests
{
    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(respond(request));
        }
    }

    [Fact]
    public async Task Parses_aspire_dashboard_data_resourceSpans_and_sends_api_key()
    {
        const string json = """
            {
              "data": {
                "resourceSpans": [
                  {
                    "resource": { "attributes": [ { "key": "service.name", "value": { "stringValue": "shop-api" } } ] },
                    "scopeSpans": [
                      {
                        "spans": [
                          {
                            "traceId": "0123456789abcdef0123456789abcdef",
                            "spanId": "0123456789abcdef",
                            "name": "GET /products",
                            "kind": 2,
                            "startTimeUnixNano": "1700000000000000000",
                            "endTimeUnixNano": "1700000000042000000"
                          }
                        ]
                      }
                    ]
                  }
                ]
              }
            }
            """;
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        using var store = new AspireTraceStore(new TraceStoreSettings(TraceStoreKinds.Aspire, "http://localhost:18888", "secret-key"), handler);

        var lookup = await store.GetTraceAsync("0123456789abcdef0123456789abcdef", DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Equal(TraceLookupOutcome.Found, lookup.Outcome);
        var span = Assert.Single(lookup.Spans);
        Assert.Equal("shop-api", span.Service);
        Assert.Equal("GET /products", span.Name);
        Assert.Equal(42, span.DurationMs, 1);
        Assert.Equal("http://localhost:18888/api/telemetry/traces/0123456789abcdef0123456789abcdef", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("secret-key", Assert.Single(handler.LastRequest.Headers.GetValues("x-api-key")));
    }

    [Fact]
    public async Task NotFound_returns_missing_and_settings_accept_aspire_kind()
    {
        var resolution = TraceStoreSettings.FromEnvironment(new Dictionary<string, string>
        {
            [TraceStoreSettings.KindKey] = "aspire",
            [TraceStoreSettings.UrlKey] = "http://localhost:18888",
        });
        Assert.True(resolution.IsConfigured);
        Assert.Equal(TraceStoreKinds.Aspire, resolution.Settings!.Kind);

        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var store = new AspireTraceStore(resolution.Settings, handler);
        var lookup = await store.GetTraceAsync("0123456789abcdef0123456789abcdef", DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(TraceLookupOutcome.NotFound, lookup.Outcome);
    }
}
