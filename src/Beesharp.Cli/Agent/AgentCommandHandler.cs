using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Beesharp.Services;

namespace Beesharp.Cli.Agent;

/// <summary>Executes <c>beesharp agent ...</c> commands against a running Beesharp server (brain 0076).</summary>
internal static class AgentCommandHandler
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record SavedProfile(string Url, string SessionId, string Token, long LastSeq = 0);

    public static async Task<int> ExecuteAsync(
        ParsedArguments parsed,
        TextWriter output,
        TextWriter error,
        HttpMessageHandler? httpHandler,
        Func<string, string?>? getEnv,
        CancellationToken ct)
    {
        var opts = parsed.Agent!;
        getEnv ??= Environment.GetEnvironmentVariable;
        var profilePath = ResolveProfilePath(opts.ProfilePath);
        using var ownedHandler = httpHandler is null ? CreateDefaultHandler() : null;
        using var http = new HttpClient(httpHandler ?? ownedHandler!, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(135);

        return parsed.Command switch
        {
            CliCommand.AgentConnect => await ConnectAsync(opts, profilePath, http, getEnv, output, ct),
            CliCommand.AgentWait => await WaitOrEventsAsync(opts, profilePath, http, getEnv, output, waitMode: true, ct),
            CliCommand.AgentEvents => await WaitOrEventsAsync(opts, profilePath, http, getEnv, output, waitMode: false, ct),
            CliCommand.AgentScreen => await ScreenAsync(opts, profilePath, http, getEnv, output, ct),
            CliCommand.AgentReply => await ReplyAsync(opts, profilePath, http, getEnv, output, error, ct),
            CliCommand.AgentProgress => await ProgressAsync(opts, profilePath, http, getEnv, output, ct),
            CliCommand.AgentNavigate => await UiCommandAsync(opts, profilePath, http, getEnv, output, error, AgentUiCommandKinds.Navigate, ct),
            CliCommand.AgentHighlight => await UiCommandAsync(opts, profilePath, http, getEnv, output, error, AgentUiCommandKinds.Highlight, ct),
            CliCommand.AgentDisconnect => await DisconnectAsync(opts, profilePath, http, getEnv, output, ct),
            _ => throw new CouldNotRunException($"Unsupported agent command '{parsed.Command}'."),
        };
    }

    private static async Task<int> ConnectAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, CancellationToken ct)
    {
        var saved = LoadProfile(profilePath);
        var baseUrl = NormalizeUrl(opts.Url ?? getEnv("BEESHARP_URL") ?? saved?.Url ?? "http://localhost:5050");
        var sessionId = opts.SessionId ?? getEnv("BEESHARP_AGENT_SESSION");
        var token = opts.Token ?? getEnv("BEESHARP_AGENT_TOKEN");
        var createdNew = false;

        var agentLabel = ResolveAgentLabel(opts.Label, getEnv);

        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(token))
        {
            var isLocal = IsLoopbackUrl(baseUrl);
            var endpoint = isLocal && !opts.ReadOnly ? $"{baseUrl}/api/agent/sessions/local" : $"{baseUrl}/api/agent/sessions";
            var resp = await SendAsync(http, () =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, endpoint);
                if (!isLocal || opts.ReadOnly)
                    req.Content = JsonContent.Create(new CreateAgentSessionRequest(agentLabel, opts.ReadOnly), options: JsonOpts);
                return req;
            }, ct);
            var created = await ReadJsonAsync<AgentSessionCreatedDto>(resp, ct);
            sessionId = created.SessionId;
            token = created.Token;
            createdNew = !isLocal || opts.ReadOnly;
        }

        var connResp = await SendAuthorizedAsync(http, HttpMethod.Post, $"{baseUrl}/api/agent/sessions/{Uri.EscapeDataString(sessionId)}/connect",
            token, new AgentConnectRequest(agentLabel), ct);
        var status = await ReadJsonAsync<AgentSessionStatusDto>(connResp, ct);

        SaveProfile(profilePath, new SavedProfile(baseUrl, sessionId, token, LastSeq: 0));

        if (opts.Json)
        {
            output.WriteLine(JsonSerializer.Serialize(new
            {
                url = baseUrl,
                sessionId,
                token,
                connected = status.Connected,
                agentLabel = status.AgentLabel,
                readOnly = status.ReadOnly,
                joinUrl = $"{baseUrl}/?agentSession={Uri.EscapeDataString(sessionId)}&agentToken={Uri.EscapeDataString(token)}",
            }, JsonOpts));
        }
        else
        {
            output.WriteLine($"Connected to {baseUrl} (session {sessionId}, label: {status.AgentLabel ?? agentLabel}).");
            if (createdNew)
                output.WriteLine($"Open in browser to pair: {baseUrl}/?agentSession={Uri.EscapeDataString(sessionId)}&agentToken={Uri.EscapeDataString(token)}");
        }
        return ExitCodes.Ok;
    }

    internal static string ResolveAgentLabel(string? explicitLabel, Func<string, string?> getEnv)
    {
        if (!string.IsNullOrWhiteSpace(explicitLabel)) return explicitLabel.Trim();
        var fromEnv = getEnv("BEESHARP_AGENT_LABEL");
        if (!string.IsNullOrWhiteSpace(fromEnv)) return fromEnv.Trim();
        if (!string.IsNullOrWhiteSpace(getEnv("ANTIGRAVITY_AGENT")) || !string.IsNullOrWhiteSpace(getEnv("ANTIGRAVITY_CONVERSATION_ID")))
            return "Antigravity";
        if (!string.IsNullOrWhiteSpace(getEnv("CLAUDECODE")) || !string.IsNullOrWhiteSpace(getEnv("CLAUDE_CODE")))
            return "Claude Code";
        if (!string.IsNullOrWhiteSpace(getEnv("CODEX_CI")) || !string.IsNullOrWhiteSpace(getEnv("CODEX_SANDBOX")) || !string.IsNullOrWhiteSpace(getEnv("CODEX_THREAD_ID")))
            return "Codex";
        if (!string.IsNullOrWhiteSpace(getEnv("CURSOR_AGENT")) || !string.IsNullOrWhiteSpace(getEnv("CURSOR_TRACE_ID")))
            return "Cursor";
        if (!string.IsNullOrWhiteSpace(getEnv("VSCODE_PID")) || string.Equals(getEnv("TERM_PROGRAM"), "vscode", StringComparison.OrdinalIgnoreCase))
            return "VS Code";
        return "CLI agent";
    }

    private static async Task<int> WaitOrEventsAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, bool waitMode, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var after = opts.AfterSeq ?? conn.LastSeq;
        var deadline = waitMode && opts.TimeoutSeconds > 0
            ? DateTimeOffset.UtcNow.AddSeconds(opts.TimeoutSeconds)
            : (DateTimeOffset?)null;

        AgentEventsResponse payload;
        while (true)
        {
            var pollSeconds = 0;
            if (waitMode)
            {
                if (deadline is { } dl)
                {
                    var remaining = (int)Math.Ceiling((dl - DateTimeOffset.UtcNow).TotalSeconds);
                    if (remaining <= 0)
                    {
                        payload = new AgentEventsResponse([], after, null, false);
                        break;
                    }
                    pollSeconds = Math.Min(45, remaining);
                }
                else
                {
                    pollSeconds = 45;
                }
            }

            var resp = await SendAuthorizedAsync(http, HttpMethod.Get,
                $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/events?after={after}&wait={pollSeconds}",
                conn.Token, null, ct);
            payload = await ReadJsonAsync<AgentEventsResponse>(resp, ct);

            if (payload.LastSeq > conn.LastSeq)
            {
                conn = conn with { LastSeq = payload.LastSeq };
                SaveProfile(profilePath, conn);
            }

            if (!waitMode || payload.Events.Count > 0) break;
            after = Math.Max(after, payload.LastSeq);
            if (deadline is { } dl2 && DateTimeOffset.UtcNow >= dl2) break;
        }

        output.WriteLine(JsonSerializer.Serialize(payload, JsonOpts));
        return ExitCodes.Ok;
    }

    private static async Task<int> ScreenAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var resp = await SendAuthorizedAsync(http, HttpMethod.Get,
            $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/screen",
            conn.Token, null, ct);
        var screen = await ReadJsonAsync<AgentUiContextDto>(resp, ct);
        output.WriteLine(JsonSerializer.Serialize(screen, JsonOpts));
        return ExitCodes.Ok;
    }

    private static async Task<int> ReplyAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, TextWriter error, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var buttons = opts.Buttons.Select((b, idx) =>
        {
            var eq = b.IndexOf('=');
            if (eq > 0 && eq < b.Length - 1) return new AgentActionButtonDto(b[..eq].Trim(), b[(eq + 1)..].Trim());
            return new AgentActionButtonDto($"act_{idx + 1}", b.Trim());
        }).ToList();

        var req = new AgentReplyRequest(
            Text: opts.Positional,
            TurnId: opts.TurnId,
            CardSpecs: opts.Cards.Count > 0 ? opts.Cards : null,
            Buttons: buttons.Count > 0 ? buttons : null,
            Changed: opts.Changed.Count > 0 ? opts.Changed : null,
            Done: !opts.Partial);

        var resp = await SendAuthorizedAsync(http, HttpMethod.Post,
            $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/reply",
            conn.Token, req, ct);
        var result = await ReadJsonAsync<AgentReplyResponse>(resp, ct);

        if (opts.Json)
            output.WriteLine(JsonSerializer.Serialize(result, JsonOpts));
        else if (result.Canceled)
            error.WriteLine($"beesharp: {result.Error ?? "Turn was canceled by the user in the browser."}");
        else
        {
            output.WriteLine("Reply sent.");
            if (result.PendingEvents.Count > 0)
                output.WriteLine($"Note: {result.PendingEvents.Count} newer browser event(s) are pending (run 'beesharp agent events').");
        }

        return result.Canceled ? ExitCodes.BeesFailed : ExitCodes.Ok;
    }

    private static async Task<int> ProgressAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var resp = await SendAuthorizedAsync(http, HttpMethod.Post,
            $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/progress",
            conn.Token, new AgentProgressRequest(opts.Positional!, opts.TurnId), ct);
        if (opts.Json) output.WriteLine(await resp.Content.ReadAsStringAsync(ct));
        else output.WriteLine($"Progress: {opts.Positional}");
        return ExitCodes.Ok;
    }

    private static async Task<int> UiCommandAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, TextWriter error, string kind, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var req = kind == AgentUiCommandKinds.Navigate
            ? new AgentUiCommandRequest(kind, TurnId: opts.TurnId, Url: opts.Positional, RunId: opts.RunId)
            : new AgentUiCommandRequest(kind, TurnId: opts.TurnId, Target: opts.Positional, Label: opts.Label, DurationMs: opts.DurationMs, Open: opts.Open, Body: opts.Body, RunId: opts.RunId);

        var resp = await SendAuthorizedAsync(http, HttpMethod.Post,
            $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/ui",
            conn.Token, req, ct);
        var result = await ReadJsonAsync<AgentUiCommandResponse>(resp, ct);

        if (opts.Json)
            output.WriteLine(JsonSerializer.Serialize(result, JsonOpts));
        else if (result.Canceled)
            error.WriteLine($"beesharp: {result.Error ?? "Turn was canceled by the user in the browser."}");
        else if (kind == AgentUiCommandKinds.Navigate)
            output.WriteLine($"Navigated browser to {opts.Positional}.");
        else
            output.WriteLine(result.Found
                ? $"Highlighted '{opts.Positional}' on {result.Page ?? "current page"}."
                : $"Target '{opts.Positional}' was not found on {result.Page ?? "current page"}.");

        return result.Canceled ? ExitCodes.BeesFailed : ExitCodes.Ok;
    }

    private static async Task<int> DisconnectAsync(
        AgentOptions opts, string profilePath, HttpClient http, Func<string, string?> getEnv, TextWriter output, CancellationToken ct)
    {
        var conn = ResolveConnection(opts, profilePath, getEnv);
        var resp = await SendAuthorizedAsync(http, HttpMethod.Post,
            $"{conn.Url}/api/agent/sessions/{Uri.EscapeDataString(conn.SessionId)}/disconnect",
            conn.Token, null, ct);
        var status = await ReadJsonAsync<AgentSessionStatusDto>(resp, ct);
        try { if (File.Exists(profilePath)) File.Delete(profilePath); } catch { }
        if (opts.Json) output.WriteLine(JsonSerializer.Serialize(status, JsonOpts));
        else output.WriteLine($"Disconnected from session {conn.SessionId}.");
        return ExitCodes.Ok;
    }

    private static SavedProfile ResolveConnection(AgentOptions opts, string profilePath, Func<string, string?> getEnv)
    {
        var saved = LoadProfile(profilePath);
        var url = opts.Url ?? getEnv("BEESHARP_URL") ?? saved?.Url;
        var sessionId = opts.SessionId ?? getEnv("BEESHARP_AGENT_SESSION") ?? saved?.SessionId;
        var token = opts.Token ?? getEnv("BEESHARP_AGENT_TOKEN") ?? saved?.Token;
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(token))
            throw new CouldNotRunException("Not connected to a Beesharp agent session. Run 'beesharp agent connect <url>' first.");
        return new SavedProfile(NormalizeUrl(url), sessionId, token, saved?.LastSeq ?? 0);
    }

    private static async Task<HttpResponseMessage> SendAuthorizedAsync(
        HttpClient http, HttpMethod method, string url, string token, object? body, CancellationToken ct) =>
        await SendAsync(http, () =>
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (body is not null) req.Content = JsonContent.Create(body, options: JsonOpts);
            return req;
        }, ct);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient http, Func<HttpRequestMessage> build, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(build(), ct); }
        catch (HttpRequestException ex) { throw new CouldNotRunException($"Could not reach Beesharp server: {ex.Message}"); }

        if (resp.IsSuccessStatusCode) return resp;
        var text = await resp.Content.ReadAsStringAsync(ct);
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var err) && err.GetString() is { Length: > 0 } msg)
                throw new CouldNotRunException($"Server returned HTTP {(int)resp.StatusCode}: {msg}");
        }
        catch (JsonException) { }
        throw new CouldNotRunException($"Server returned HTTP {(int)resp.StatusCode}.");
    }

    private static async Task<T> ReadJsonAsync<T>(HttpResponseMessage resp, CancellationToken ct) =>
        await resp.Content.ReadFromJsonAsync<T>(JsonOpts, ct)
        ?? throw new CouldNotRunException("Server returned an empty response.");

    private static string ResolveProfilePath(string? overridePath)
    {
        if (!string.IsNullOrWhiteSpace(overridePath)) return overridePath;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(string.IsNullOrWhiteSpace(home) ? "." : home, ".beesharp", "agent-session.json");
    }

    private static SavedProfile? LoadProfile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<SavedProfile>(File.ReadAllText(path), JsonOpts);
        }
        catch { return null; }
    }

    private static void SaveProfile(string path, SavedProfile profile)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(profile, JsonOpts));
    }

    private static string NormalizeUrl(string url) => url.Trim().TrimEnd('/');

    private static bool IsLoopbackUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));

    private static HttpClientHandler CreateDefaultHandler() => new()
    {
        // Allow ASP.NET Core / Aspire self-signed dev certificates on localhost only.
        ServerCertificateCustomValidationCallback = (req, _, _, errors) =>
            errors == System.Net.Security.SslPolicyErrors.None
            || (req.RequestUri is { } u && (u.IsLoopback || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase))),
    };
}
