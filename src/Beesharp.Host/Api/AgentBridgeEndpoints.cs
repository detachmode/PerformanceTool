using System.Net;
using System.Text.Json;
using Beesharp.Services;

namespace Beesharp.Api;

/// <summary>
/// Maps the harness-agnostic agent bridge REST and SSE endpoints under <c>/api/agent</c> (brain 0076).
/// Every session is isolated by a 256-bit bearer token so multiple users can share one Beesharp server safely.
/// </summary>
public static class AgentBridgeEndpoints
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    /// <summary>Maps all <c>/api/agent/*</c> endpoints onto <paramref name="app"/>.</summary>
    public static IEndpointRouteBuilder MapAgentBridgeEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agent");

        // Create a new token-scoped session (explicit pairing for remote or multi-user servers).
        group.MapPost("/sessions", (CreateAgentSessionRequest? request, AgentBridgeHub hub) =>
            Results.Ok(hub.CreateSession(request?.Label, request?.ReadOnly ?? false)));

        // Localhost-only convenience endpoint: returns or creates the default local session so solo dev needs zero copy-paste.
        group.MapPost("/sessions/local", (HttpContext http, AgentBridgeHub hub) =>
        {
            if (!IsLocalRequest(http))
                return Results.Json(new { error = "Automatic local pairing is only available on localhost." }, statusCode: StatusCodes.Status403Forbidden);
            return Results.Ok(hub.GetOrCreateLocalSession());
        });

        // Session connection status.
        group.MapGet("/sessions/{id}/status", (string id, HttpContext http, AgentBridgeHub hub) =>
            Authorize(id, http, hub, out var session) ? Results.Ok(session!.GetStatus()) : Unauthorized());

        // Session chat transcript (restored when a browser tab reloads or opens the same session).
        group.MapGet("/sessions/{id}/history", (string id, HttpContext http, AgentBridgeHub hub) =>
            Authorize(id, http, hub, out var session) ? Results.Ok(session!.GetHistory()) : Unauthorized());

        // Agent CLI attaches to a session.
        group.MapPost("/sessions/{id}/connect", (string id, AgentConnectRequest? req, HttpContext http, AgentBridgeHub hub) =>
            Authorize(id, http, hub, out var session) ? Results.Ok(hub.ConnectAgent(session!, req?.Label)) : Unauthorized());

        // Agent CLI detaches from a session.
        group.MapPost("/sessions/{id}/disconnect", (string id, HttpContext http, AgentBridgeHub hub) =>
            Authorize(id, http, hub, out var session) ? Results.Ok(hub.DisconnectAgent(session!)) : Unauthorized());

        // Delete a session entirely.
        group.MapDelete("/sessions/{id}", (string id, HttpContext http, AgentBridgeHub hub) =>
        {
            if (!Authorize(id, http, hub, out _)) return Unauthorized();
            return hub.DeleteSession(id) ? Results.NoContent() : Results.NotFound();
        });

        // Browser → Agent: submit chat message or card action button click with UI context.
        group.MapPost("/sessions/{id}/messages", (string id, AgentUserMessageRequest req, HttpContext http, AgentBridgeHub hub) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            try
            {
                return Results.Ok(hub.PostBrowserMessage(session!, req));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // Browser → Agent: cooperative Stop (cancels active turn immediately and notifies agent).
        group.MapPost("/sessions/{id}/cancel", (string id, AgentCancelRequest? req, HttpContext http, AgentBridgeHub hub) =>
            Authorize(id, http, hub, out var session) ? Results.Ok(hub.CancelTurn(session!, req?.TurnId)) : Unauthorized());

        // Agent CLI: long-poll or non-blocking read of browser events (messages, actions, cancel).
        group.MapGet("/sessions/{id}/events", async (string id, long? after, int? wait, HttpContext http, AgentBridgeHub hub, CancellationToken ct) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            return Results.Ok(await hub.WaitForEventsAsync(session!, after ?? 0, wait ?? 0, ct));
        });

        // Agent CLI → Browser: post markdown reply + ViewCards (pre-built or resolved from CardSpecs) + action buttons.
        group.MapPost("/sessions/{id}/reply", async (string id, AgentReplyRequest req, HttpContext http, AgentBridgeHub hub, RunQueryService queries, CancellationToken ct) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            var cards = new List<ViewItemDto>();
            if (req.Cards is { Count: > 0 }) cards.AddRange(req.Cards);
            if (req.CardSpecs is { Count: > 0 })
            {
                foreach (var spec in req.CardSpecs)
                {
                    if (await queries.ResolveCardSpecAsync(spec, ct) is { } resolved)
                        cards.Add(resolved);
                }
            }
            return Results.Ok(hub.PostAgentReply(session!, req, cards));
        });

        // Agent CLI → Browser: live progress status line while working on a turn.
        group.MapPost("/sessions/{id}/progress", (string id, AgentProgressRequest req, HttpContext http, AgentBridgeHub hub) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            var ok = hub.PostProgress(session!, req);
            return Results.Ok(new { accepted = ok });
        });

        // Agent CLI → Browser: navigate or highlight a semantic data-ui-target.
        group.MapPost("/sessions/{id}/ui", async (string id, AgentUiCommandRequest req, HttpContext http, AgentBridgeHub hub, CancellationToken ct) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            return Results.Ok(await hub.PostUiCommandAsync(session!, req, ct));
        });

        // Browser → Server: acknowledge a navigate/highlight command with { found, page }.
        group.MapPost("/sessions/{id}/ui/ack", (string id, AgentUiAckRequest ack, HttpContext http, AgentBridgeHub hub) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            hub.AckUiCommand(session!, ack);
            return Results.NoContent();
        });

        // Browser → Server: push current screen snapshot (page + visible data-ui-target domain IDs).
        group.MapPost("/sessions/{id}/screen", (string id, AgentScreenReportRequest req, HttpContext http, AgentBridgeHub hub) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            hub.UpdateScreen(session!, req.Screen);
            return Results.NoContent();
        });

        // Agent CLI: read the browser's current screen snapshot (requests a fresh one over SSE when a tab is open).
        group.MapGet("/sessions/{id}/screen", async (string id, HttpContext http, AgentBridgeHub hub, CancellationToken ct) =>
        {
            if (!Authorize(id, http, hub, out var session)) return Unauthorized();
            var screen = await hub.GetScreenAsync(session!, ct);
            return screen is not null ? Results.Ok(screen) : Results.NotFound(new { error = "No browser screen snapshot available yet." });
        });

        // Browser SSE stream: receives reply, navigate, highlight, status, cancel, and screen_request events.
        group.MapGet("/sessions/{id}/stream", async (string id, HttpContext http, AgentBridgeHub hub, CancellationToken ct) =>
        {
            if (!Authorize(id, http, hub, out var session))
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            http.Response.Headers["X-Accel-Buffering"] = "no";

            // Send a ": keepalive" SSE comment every 25 s so Kubernetes Ingress / nginx / Envoy / ALB proxies
            // (which often default to 60 s idle read timeout) never drop an idle browser stream.
            await using var enumerator = hub.SubscribeBrowserAsync(session!, ct).GetAsyncEnumerator(ct);
            Task<bool>? nextTask = null;
            while (!ct.IsCancellationRequested)
            {
                nextTask ??= enumerator.MoveNextAsync().AsTask();
                var delayTask = Task.Delay(TimeSpan.FromSeconds(25), ct);
                var winner = await Task.WhenAny(nextTask, delayTask);
                if (winner == nextTask)
                {
                    var hasNext = await nextTask;
                    nextTask = null;
                    if (!hasNext) break;
                    var json = JsonSerializer.Serialize(enumerator.Current, JsonOpts);
                    await http.Response.WriteAsync($"data: {json}\n\n", ct);
                    await http.Response.Body.FlushAsync(ct);
                }
                else
                {
                    await http.Response.WriteAsync(": keepalive\n\n", ct);
                    await http.Response.Body.FlushAsync(ct);
                }
            }
        });

        return app;
    }

    private static bool Authorize(string sessionId, HttpContext http, AgentBridgeHub hub, out AgentBridgeHub.BridgeSession? session)
    {
        var token = ExtractToken(http);
        return hub.TryAuthorize(sessionId, token, out session);
    }

    private static string? ExtractToken(HttpContext http)
    {
        var auth = http.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return auth["Bearer ".Length..].Trim();
        var queryToken = http.Request.Query["token"].ToString();
        return string.IsNullOrWhiteSpace(queryToken) ? null : queryToken.Trim();
    }

    private static bool IsLocalRequest(HttpContext http)
    {
        var remote = http.Connection.RemoteIpAddress;
        if (remote is not null && !IPAddress.IsLoopback(remote)) return false;
        var host = http.Request.Host.Host;
        return string.IsNullOrEmpty(host)
            || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host == "127.0.0.1"
            || host == "::1";
    }

    private static IResult Unauthorized() =>
        Results.Json(new { error = "Invalid or missing agent session token." }, statusCode: StatusCodes.Status401Unauthorized);
}
