using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Beesharp.Cli.Agent;
using Beesharp.Services;

namespace Beesharp.Cli.Tests;

/// <summary>Tests for <c>beesharp agent</c> CLI argument parsing and HTTP commands (brain 0076).</summary>
public sealed class AgentCliTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Agent_connect_wait_screen_reply_navigate_highlight_and_disconnect_round_trip()
    {
        var profilePath = Path.Combine(Path.GetTempPath(), "beesharp-agent-profile-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var recorded = new List<(string Method, string Path, string? Body)>();
            var handler = new StubHandler(async (req, ct) =>
            {
                var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
                var path = req.RequestUri!.PathAndQuery;
                recorded.Add((req.Method.Method, path, body));

                if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/local")
                    return JsonOk(new AgentSessionCreatedDto("sess1", "tok1", false, false, null, DateTimeOffset.UtcNow));
                if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess1/connect")
                    return JsonOk(new AgentSessionStatusDto("sess1", true, "Antigravity", false, null, DateTimeOffset.UtcNow));
                if (req.Method == HttpMethod.Get && path.StartsWith("/api/agent/sessions/sess1/events", StringComparison.Ordinal))
                    return JsonOk(new AgentEventsResponse(
                        [new AgentEventDto(1, AgentEventTypes.Message, "t_1", DateTimeOffset.UtcNow, "Why is B42 slow?", null, new AgentUiContextDto("/scenario/1?bee=42", "r1", 1, 42))],
                        1, "t_1", false));
                if (req.Method == HttpMethod.Get && path == "/api/agent/sessions/sess1/screen")
                    return JsonOk(new AgentUiContextDto("/calls", "r1", Endpoint: "POST /checkout", Targets: ["endpoint:POST /checkout"]));
                if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess1/reply")
                    return JsonOk(new AgentReplyResponse(true, false, "t_1", []));
                if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess1/ui")
                    return JsonOk(new AgentUiCommandResponse(true, false, true, "/calls"));
                if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess1/disconnect")
                    return JsonOk(new AgentSessionStatusDto("sess1", false, null, false, null, DateTimeOffset.UtcNow));
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            var (cExit, cOut, cErr) = await RunCliAsync(["agent", "connect", "http://localhost:5050", "--label", "Antigravity", "--profile", profilePath, "--json"], handler);
            Assert.Equal(ExitCodes.Ok, cExit);
            Assert.Contains("sess1", cOut);
            Assert.Empty(cErr);

            var (wExit, wOut, _) = await RunCliAsync(["agent", "wait", "--timeout", "1", "--profile", profilePath], handler);
            Assert.Equal(ExitCodes.Ok, wExit);
            Assert.Contains("Why is B42 slow?", wOut);

            var (sExit, sOut, _) = await RunCliAsync(["agent", "screen", "--profile", profilePath], handler);
            Assert.Equal(ExitCodes.Ok, sExit);
            Assert.Contains("POST /checkout", sOut);

            var (rExit, rOut, _) = await RunCliAsync(["agent", "reply", "DB lock", "--turn", "t_1", "--card", "bee:r1:42", "--button", "Re-run 2x", "--profile", profilePath, "--json"], handler);
            Assert.Equal(ExitCodes.Ok, rExit);
            Assert.Contains("\"accepted\": true", rOut);

            var (nExit, nOut, _) = await RunCliAsync(["agent", "navigate", "/calls", "--turn", "t_1", "--profile", profilePath], handler);
            Assert.Equal(ExitCodes.Ok, nExit);
            Assert.Contains("Navigated browser to /calls", nOut);

            var (hExit, hOut, _) = await RunCliAsync(["agent", "highlight", "bee:42", "--label", "Slow", "--open", "--profile", profilePath], handler);
            Assert.Equal(ExitCodes.Ok, hExit);
            Assert.Contains("Highlighted 'bee:42'", hOut);

            var (dExit, _, _) = await RunCliAsync(["agent", "disconnect", "--profile", profilePath], handler);
            Assert.Equal(ExitCodes.Ok, dExit);
            Assert.False(File.Exists(profilePath));
        }
        finally
        {
            try { if (File.Exists(profilePath)) File.Delete(profilePath); } catch { }
        }
    }

    [Fact]
    public void ResolveAgentLabel_detects_harness_from_environment_and_respects_explicit_override()
    {
        Assert.Equal("Custom", AgentCommandHandler.ResolveAgentLabel("Custom", _ => "1"));
        Assert.Equal("MyEnv", AgentCommandHandler.ResolveAgentLabel(null, k => k == "BEESHARP_AGENT_LABEL" ? "MyEnv" : null));
        Assert.Equal("Antigravity", AgentCommandHandler.ResolveAgentLabel(null, k => k == "ANTIGRAVITY_AGENT" ? "1" : null));
        Assert.Equal("Claude Code", AgentCommandHandler.ResolveAgentLabel(null, k => k == "CLAUDECODE" ? "1" : null));
        Assert.Equal("Codex", AgentCommandHandler.ResolveAgentLabel(null, k => k == "CODEX_THREAD_ID" ? "abc" : null));
        Assert.Equal("Cursor", AgentCommandHandler.ResolveAgentLabel(null, k => k == "CURSOR_AGENT" ? "1" : null));
        Assert.Equal("VS Code", AgentCommandHandler.ResolveAgentLabel(null, k => k == "VSCODE_PID" ? "1234" : null));
        Assert.Equal("CLI agent", AgentCommandHandler.ResolveAgentLabel(null, _ => null));
    }

    private static async Task<(int Exit, string Out, string Err)> RunCliAsync(string[] args, HttpMessageHandler handler)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await CliApp.RunAsync(args, output, error, CancellationToken.None, null, handler, _ => null);
        return (exit, output.ToString(), error.ToString());
    }

    private static HttpResponseMessage JsonOk(object payload) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(payload, options: Json) };

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => fn(request, cancellationToken);
    }
}
