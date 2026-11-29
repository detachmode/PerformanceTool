using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Beesharp.Services;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Beesharp.Tests;

/// <summary>End-to-end host tests for the harness-agnostic agent bridge (<c>/api/agent/*</c>, brain 0076).</summary>
public sealed class HostAgentBridgeTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Sessions_are_isolated_by_token_and_deliver_messages_replies_cancel_and_ui_commands()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "beesharp-bridge-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var builder = BeesharpApp.CreateBuilder(["--urls", "http://127.0.0.1:0"], new BeesharpAppOptions { IncludeBuiltInScenarios = false });
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:Provider"] = "Memory",
                ["Presets:Directory"] = Path.Combine(tempRoot, "presets"),
                ["Environments:Directory"] = Path.Combine(tempRoot, "environments"),
                ["Scripts:Directory"] = Path.Combine(tempRoot, "scripts"),
            });

            await using var app = builder.Build();
            await app.InitializeAsync();
            await app.WebApplication.StartAsync();

            try
            {
                var addr = app.WebApplication.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
                using var http = new HttpClient { BaseAddress = new Uri(addr) };

                // 1. Create two isolated sessions (Alice and Bob).
                var alice = await (await http.PostAsJsonAsync("/api/agent/sessions", new CreateAgentSessionRequest("Alice"), Json))
                    .Content.ReadFromJsonAsync<AgentSessionCreatedDto>(Json);
                var bob = await (await http.PostAsJsonAsync("/api/agent/sessions", new CreateAgentSessionRequest("Bob"), Json))
                    .Content.ReadFromJsonAsync<AgentSessionCreatedDto>(Json);
                Assert.NotNull(alice);
                Assert.NotNull(bob);
                Assert.NotEqual(alice!.SessionId, bob!.SessionId);
                Assert.NotEqual(alice.Token, bob.Token);

                // Bob's token cannot access Alice's session.
                using (var wrongToken = Auth(HttpMethod.Get, $"/api/agent/sessions/{alice.SessionId}/status", bob.Token))
                {
                    var resp = await http.SendAsync(wrongToken);
                    Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
                }

                // 2. Connect Alice's harness and open Alice's browser SSE stream.
                using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                using var sseReq = new HttpRequestMessage(HttpMethod.Get, $"/api/agent/sessions/{alice.SessionId}/stream?token={Uri.EscapeDataString(alice.Token)}");
                using var sseResp = await http.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
                sseResp.EnsureSuccessStatusCode();
                using var reader = new StreamReader(await sseResp.Content.ReadAsStreamAsync(sseCts.Token));

                // Initial SSE status event (disconnected).
                var initial = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Status, initial.Type);
                Assert.False(initial.Connected);

                // Connect CLI -> browser receives Connected=true SSE.
                using (var connReq = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/connect", alice.Token, new AgentConnectRequest("Antigravity")))
                {
                    var st = await (await http.SendAsync(connReq)).Content.ReadFromJsonAsync<AgentSessionStatusDto>(Json);
                    Assert.True(st!.Connected);
                    Assert.Equal("Antigravity", st.AgentLabel);
                }
                var connectedEv = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Status, connectedEv.Type);
                Assert.True(connectedEv.Connected);
                Assert.Equal("Antigravity", connectedEv.AgentLabel);

                // 3. Browser posts a message with UI context -> agent long-poll receives it immediately.
                var waitTask = Task.Run(async () =>
                {
                    using var req = Auth(HttpMethod.Get, $"/api/agent/sessions/{alice.SessionId}/events?after=0&wait=5", alice.Token);
                    return await (await http.SendAsync(req)).Content.ReadFromJsonAsync<AgentEventsResponse>(Json);
                });

                var ctx = new AgentUiContextDto("/scenario/1?bee=42", "run_1", Entry: 1, Bee: 42, Tab: "calls", Targets: ["bee:42", "scenario:1"]);
                AgentUserMessageResponse? msgResp;
                using (var msgReq = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/messages", alice.Token, new AgentUserMessageRequest("Why is B42 slow?", Context: ctx)))
                {
                    msgResp = await (await http.SendAsync(msgReq)).Content.ReadFromJsonAsync<AgentUserMessageResponse>(Json);
                    Assert.NotNull(msgResp);
                    Assert.True(msgResp!.Queued);
                }

                var events = await waitTask;
                Assert.Single(events!.Events);
                Assert.Equal("Why is B42 slow?", events.Events[0].Text);
                Assert.Equal(42, events.Events[0].Context?.Bee);
                Assert.Equal("beesharp-ui", events.Events[0].Source);

                // Picking up the event automatically broadcasts a live Progress SSE event to the browser.
                var progressEv = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Progress, progressEv.Type);
                Assert.Contains("Antigravity", progressEv.Text);

                // 4. Agent replies with action buttons -> browser receives reply over SSE.
                using (var repReq = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/reply", alice.Token,
                    new AgentReplyRequest("DB lock on step 3.", TurnId: msgResp!.TurnId, Buttons: [new AgentActionButtonDto("rerun", "Re-run 2x")])))
                {
                    var rep = await (await http.SendAsync(repReq)).Content.ReadFromJsonAsync<AgentReplyResponse>(Json);
                    Assert.True(rep!.Accepted);
                    Assert.False(rep.Canceled);
                }
                var replyEv = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Reply, replyEv.Type);
                Assert.Equal("DB lock on step 3.", replyEv.Text);
                Assert.Single(replyEv.Buttons!);

                // History endpoint returns both the user message and the agent reply for tab reloads.
                using (var histReq = Auth(HttpMethod.Get, $"/api/agent/sessions/{alice.SessionId}/history", alice.Token))
                {
                    var hist = await (await http.SendAsync(histReq)).Content.ReadFromJsonAsync<List<AgentTranscriptEntryDto>>(Json);
                    Assert.NotNull(hist);
                    Assert.Equal(2, hist!.Count);
                    Assert.True(hist[0].FromUser);
                    Assert.Equal("Why is B42 slow?", hist[0].Text);
                    Assert.False(hist[1].FromUser);
                    Assert.Equal("DB lock on step 3.", hist[1].Text);
                }

                // 5. Highlight command waits for browser ack and returns { found, page }.
                var highlightTask = Task.Run(async () =>
                {
                    using var req = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/ui", alice.Token,
                        new AgentUiCommandRequest(AgentUiCommandKinds.Highlight, Target: "bee:42", Label: "Slow lock"));
                    return await (await http.SendAsync(req)).Content.ReadFromJsonAsync<AgentUiCommandResponse>(Json);
                });

                var hlEv = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Highlight, hlEv.Type);
                Assert.Equal("bee:42", hlEv.Target);
                Assert.NotNull(hlEv.CommandId);

                using (var ackReq = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/ui/ack", alice.Token,
                    new AgentUiAckRequest(hlEv.CommandId!, true, "/scenario/1")))
                {
                    var ackResp = await http.SendAsync(ackReq);
                    Assert.Equal(HttpStatusCode.NoContent, ackResp.StatusCode);
                }

                var hlRes = await highlightTask;
                Assert.True(hlRes!.Accepted);
                Assert.True(hlRes.Found);
                Assert.Equal("/scenario/1", hlRes.Page);

                // 6. Cooperative Stop: canceling a turn rejects late replies for that turnId.
                AgentUserMessageResponse? turn2;
                using (var m2 = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/messages", alice.Token, new AgentUserMessageRequest("Check everything")))
                    turn2 = await (await http.SendAsync(m2)).Content.ReadFromJsonAsync<AgentUserMessageResponse>(Json);

                using (var cancelReq = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/cancel", alice.Token, new AgentCancelRequest(turn2!.TurnId)))
                {
                    var cancelRes = await (await http.SendAsync(cancelReq)).Content.ReadFromJsonAsync<AgentCancelResponse>(Json);
                    Assert.True(cancelRes!.Canceled);
                }
                var cancelEv = await ReadSseAsync(reader, sseCts.Token);
                Assert.Equal(AgentBrowserEventTypes.Cancel, cancelEv.Type);

                using (var staleReply = Auth(HttpMethod.Post, $"/api/agent/sessions/{alice.SessionId}/reply", alice.Token,
                    new AgentReplyRequest("Too late", TurnId: turn2.TurnId)))
                {
                    var rep = await (await http.SendAsync(staleReply)).Content.ReadFromJsonAsync<AgentReplyResponse>(Json);
                    Assert.False(rep!.Accepted);
                    Assert.True(rep.Canceled);
                }
            }
            finally
            {
                await app.WebApplication.StopAsync();
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static HttpRequestMessage Auth(HttpMethod method, string path, string token, object? body = null)
    {
        var req = new HttpRequestMessage(method, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        return req;
    }

    private static async Task<AgentBrowserEventDto> ReadSseAsync(StreamReader reader, CancellationToken ct)
    {
        while (true)
        {
            var line = await reader.ReadLineAsync(ct) ?? throw new InvalidOperationException("SSE stream ended unexpectedly.");
            if (line.StartsWith("data: ", StringComparison.Ordinal))
                return JsonSerializer.Deserialize<AgentBrowserEventDto>(line["data: ".Length..], Json)!;
        }
    }
}
