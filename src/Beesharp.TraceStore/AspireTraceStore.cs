using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Beesharp.Services.TraceStore;

/// <summary>
/// Fetches traces from the .NET Aspire Dashboard Telemetry API: <c>GET /api/telemetry/traces/{traceId}</c>,
/// which returns OTLP JSON (<c>{"data":{"resourceSpans":[...]}}</c>) with every span of the trace across all services,
/// or <c>404</c> when the trace is not in the dashboard.
/// </summary>
public sealed class AspireTraceStore : ITraceStore, IDisposable
{
    private readonly HttpClient http;

    /// <summary>Creates the store for an Aspire Dashboard URL.</summary>
    /// <param name="settings">The URL and optional API key (<see cref="TraceStoreSettings.Token"/>, sent as <c>x-api-key</c>).</param>
    /// <param name="handler">The HTTP handler (tests pass a fake dashboard); a default handler with a 5 s connect timeout when <see langword="null"/>.</param>
    public AspireTraceStore(TraceStoreSettings settings, HttpMessageHandler? handler = null)
    {
        Url = settings.Url.TrimEnd('/');
        http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }, disposeHandler: true)
        {
            BaseAddress = new Uri(Url + "/"),
            Timeout = TimeSpan.FromSeconds(15),
        };
        if (!string.IsNullOrEmpty(settings.Token))
            http.DefaultRequestHeaders.TryAddWithoutValidation("x-api-key", settings.Token);
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    /// <summary>The dashboard base URL.</summary>
    public string Url { get; }

    /// <inheritdoc />
    public string Kind => TraceStoreKinds.Aspire;

    /// <inheritdoc />
    public string Description => $"Aspire at {Url}";

    /// <inheritdoc />
    public async Task<TraceLookup> GetTraceAsync(string traceId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var path = $"api/telemetry/traces/{Uri.EscapeDataString(traceId)}";
        try
        {
            using var response = await http.GetAsync(path, HttpCompletionOption.ResponseContentRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return TraceLookup.Missing;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return TraceLookup.Failed($"{Description} refused the request (HTTP {(int)response.StatusCode}); check TraceStore.Token");
            if (!response.IsSuccessStatusCode)
                return TraceLookup.Failed($"{Description} answered HTTP {(int)response.StatusCode} {response.ReasonPhrase}");

            var body = await response.Content.ReadAsByteArrayAsync(ct);
            var spans = JaegerTraceStore.Parse(body, out var error);
            if (error is not null) return error.Value.Code == 404 ? TraceLookup.Missing : TraceLookup.Failed($"{Description} answered: {error.Value.Message}");
            return spans is null ? TraceLookup.Failed($"{Description} answered something that is not OTLP JSON")
                : spans.Count == 0 ? TraceLookup.Missing
                : new TraceLookup(TraceLookupOutcome.Found, spans);
        }
        catch (HttpRequestException ex)
        {
            return TraceLookup.Unreachable($"{Description} could not be reached: {ex.InnerException?.Message ?? ex.Message}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return TraceLookup.Unreachable($"{Description} did not answer in time");
        }
        catch (JsonException ex)
        {
            return TraceLookup.Failed($"{Description} answered unreadable JSON: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public void Dispose() => http.Dispose();
}
