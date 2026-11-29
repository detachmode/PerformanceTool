using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Beesharp.Client.Assistant;

/// <summary>Raised when the server refuses or fails an agent bridge request; the message is meant for the user.</summary>
public sealed class AssistantException(string message) : Exception(message);

// Shapes of the run queries the cards use (GET /api/runs/{id}/summary and /bees). 0-based indexes, like the rest of /api/runs.
public sealed record AssistantEntryDto(int Entry, string Label, int Starts, int Finished, int InFlight, int Failed, int SlowBees, int SlowCalls, int Dropped, double BeesPerMinute);

public sealed record AssistantRunDto(
    string RunId, string State, double ElapsedSeconds, DateTimeOffset StartedUtc, int TotalBees, int FailedBees, int SlowBees, long TotalLogs, string? Error,
    List<AssistantEntryDto> Entries);

public sealed record AssistantBeeDto(int Sequence, int Entry, double StartedAt, double DurationMs, int? StatusCode, long Bytes, string? Error, int SlowCalls)
{
    public string Outcome => Error is not null ? "failed" : SlowCalls > 0 ? "slow" : "ok";
}

public sealed record AssistantBeePageDto(long Total, List<AssistantBeeDto> Items);

/// <summary>HTTP client for <c>/api/agent</c> (the harness bridge, brain 0076) and the read-only run queries used by <c>ViewCard</c>s (brain 0049).</summary>
public sealed class AssistantClient(HttpClient http)
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    public async Task<AgentSessionCreatedDto?> CreateSessionAsync(bool readOnly = false, CancellationToken ct = default)
    {
        try
        {
            var resp = await http.PostAsJsonAsync("api/agent/sessions", new CreateAgentSessionRequest(ReadOnly: readOnly), JsonOpts, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<AgentSessionCreatedDto>(JsonOpts, ct);
        }
        catch { return null; }
    }

    public async Task<AgentSessionCreatedDto?> GetOrCreateLocalSessionAsync(CancellationToken ct = default)
    {
        try
        {
            var resp = await http.PostAsync("api/agent/sessions/local", null, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<AgentSessionCreatedDto>(JsonOpts, ct);
        }
        catch { return null; }
    }

    public async Task<AgentSessionStatusDto?> GetSessionStatusAsync(string sessionId, string token, CancellationToken ct = default)
    {
        try
        {
            using var req = Authorized(HttpMethod.Get, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/status", token);
            var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<AgentSessionStatusDto>(JsonOpts, ct);
        }
        catch { return null; }
    }

    public async Task<IReadOnlyList<AgentTranscriptEntryDto>?> GetHistoryAsync(string sessionId, string token, CancellationToken ct = default)
    {
        try
        {
            using var req = Authorized(HttpMethod.Get, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/history", token);
            var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<List<AgentTranscriptEntryDto>>(JsonOpts, ct);
        }
        catch { return null; }
    }

    public async Task<AgentUserMessageResponse> SendMessageAsync(string sessionId, string token, AgentUserMessageRequest body, CancellationToken ct = default)
    {
        HttpResponseMessage resp;
        try
        {
            using var req = Authorized(HttpMethod.Post, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/messages", token, body);
            resp = await http.SendAsync(req, ct);
        }
        catch (HttpRequestException) { throw new AssistantException("The server could not be reached."); }

        if (resp.IsSuccessStatusCode)
            return await resp.Content.ReadFromJsonAsync<AgentUserMessageResponse>(JsonOpts, ct)
                ?? throw new AssistantException("The server sent an empty answer.");
        throw new AssistantException(await ReadErrorAsync(resp, ct));
    }

    public async Task<AgentCancelResponse?> CancelTurnAsync(string sessionId, string token, string? turnId = null, CancellationToken ct = default)
    {
        try
        {
            using var req = Authorized(HttpMethod.Post, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/cancel", token, new AgentCancelRequest(turnId));
            var resp = await http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            return await resp.Content.ReadFromJsonAsync<AgentCancelResponse>(JsonOpts, ct);
        }
        catch { return null; }
    }

    public async Task AckUiCommandAsync(string sessionId, string token, AgentUiAckRequest ack, CancellationToken ct = default)
    {
        try
        {
            using var req = Authorized(HttpMethod.Post, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/ui/ack", token, ack);
            await http.SendAsync(req, ct);
        }
        catch { }
    }

    public async Task ReportScreenAsync(string sessionId, string token, AgentUiContextDto screen, CancellationToken ct = default)
    {
        try
        {
            using var req = Authorized(HttpMethod.Post, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/screen", token, new AgentScreenReportRequest(screen));
            await http.SendAsync(req, ct);
        }
        catch { }
    }

    public async Task DeleteSessionAsync(string sessionId, string token)
    {
        try
        {
            using var req = Authorized(HttpMethod.Delete, $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}", token);
            await http.SendAsync(req);
        }
        catch { }
    }

    public async Task<AssistantRunDto?> GetRunAsync(string runId, CancellationToken ct = default)
    {
        try { return await http.GetFromJsonAsync<AssistantRunDto>($"api/runs/{Uri.EscapeDataString(runId)}/summary", JsonOpts, ct); }
        catch { return null; }
    }

    /// <summary>Bees of a run (0-based entry), failed first, paged. Up to 5000 per request.</summary>
    public async Task<AssistantBeePageDto?> GetBeesAsync(string runId, int? entry, string? outcome, int offset, int limit, CancellationToken ct = default)
    {
        var url = $"api/runs/{Uri.EscapeDataString(runId)}/bees?offset={offset}&limit={limit}"
            + (entry is { } e ? $"&entry={e}" : "") + (string.IsNullOrEmpty(outcome) ? "" : $"&outcome={Uri.EscapeDataString(outcome)}");
        try { return await http.GetFromJsonAsync<AssistantBeePageDto>(url, JsonOpts, ct); }
        catch { return null; }
    }

    /// <summary>Exactly these bees (0-based sequences); unknown ones are left out.</summary>
    public async Task<AssistantBeePageDto?> GetBeesAsync(string runId, IEnumerable<int> sequences, CancellationToken ct = default)
    {
        try { return await http.GetFromJsonAsync<AssistantBeePageDto>($"api/runs/{Uri.EscapeDataString(runId)}/bees?sequences={string.Join(',', sequences)}", JsonOpts, ct); }
        catch { return null; }
    }

    public async Task<StoredBeeDetail?> GetBeeDetailAsync(string runId, int sequence, CancellationToken ct = default)
    {
        try { return await http.GetFromJsonAsync<StoredBeeDetail>($"api/runs/{Uri.EscapeDataString(runId)}/bees/{sequence}", JsonOpts, ct); }
        catch { return null; }
    }

    /// <summary>One page of the log lines of a run with the same filters as the Logs page (0-based entry and bee).</summary>
    public async Task<LogPageResult?> GetLogsAsync(string runId, ViewQueryDto q, int offset, int limit, CancellationToken ct = default)
    {
        var parts = new List<string> { $"offset={offset}", $"limit={limit}" };
        if (q.Entry is { } e) parts.Add($"entry={e - 1}");
        if (q.Bee is { } b) parts.Add($"bee={b - 1}");
        if (q.FailedBees is true) parts.Add("failed=true");
        if (q.SlowBees is true) parts.Add("slow=true");
        if (q.Levels is { Count: > 0 } lv) parts.Add($"levels={Uri.EscapeDataString(string.Join(',', lv))}");
        if (!string.IsNullOrWhiteSpace(q.Search)) parts.Add($"search={Uri.EscapeDataString(q.Search)}");
        try { return await http.GetFromJsonAsync<LogPageResult>($"api/runs/{Uri.EscapeDataString(runId)}/logs?{string.Join('&', parts)}", JsonOpts, ct); }
        catch { return null; }
    }

    private static HttpRequestMessage Authorized(HttpMethod method, string url, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body, options: JsonOpts);
        return req;
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        var text = await resp.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var e) && e.GetString() is { Length: > 0 } msg) return msg;
        }
        catch (JsonException) { }
        return $"The agent bridge answered with HTTP {(int)resp.StatusCode}.";
    }
}
