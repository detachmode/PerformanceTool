using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Beesharp.Client.Assistant;
using Beesharp.Client.Calls;
using Beesharp.Client.Data;
using Beesharp.Client.Environments;
using Beesharp.Client.Logs;
using Beesharp.Client.Runs;
using Beesharp.Services.Scenarios;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Beesharp.Client.Tests;

/// <summary>Unit tests for <see cref="AssistantClient"/> and <see cref="AssistantState"/> on the harness agent bridge (brain 0076).</summary>
public sealed class AssistantClientAndStateTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task State_creates_session_handles_sse_events_sends_messages_and_cancels()
    {
        var calls = new List<(string Method, string Path)>();
        var handler = new StubHandler(req =>
        {
            var path = req.RequestUri!.PathAndQuery;
            calls.Add((req.Method.Method, path));
            if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/local")
                return JsonOk(new AgentSessionCreatedDto("sess-1", "tok-1", false, false, null, DateTimeOffset.UtcNow));
            if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess-1/messages")
                return JsonOk(new AgentUserMessageResponse("t_1", 1, true));
            if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess-1/cancel")
                return JsonOk(new AgentCancelResponse(true, "t_1"));
            if (req.Method == HttpMethod.Post && path == "/api/agent/sessions/sess-1/ui/ack")
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler) { BaseAddress = new Uri("http://localhost:5050/") };
        var client = new AssistantClient(http);
        var mode = new DataModeState(new NoOpJsRuntime(), initialFakeMode: false);
        var nav = new TestNav("http://localhost:5050/");
        var catalog = new ScenarioCatalog([]);
        var envs = new ApiEnvironmentSource(http);
        var api = new ApiRunSource(http, catalog, envs);
        var scripts = new ScriptApiClient(http, catalog);
        var state = new AssistantState(client, mode, api, envs, scripts, new LogsLinks(nav), new CallsLinks(nav), new EnvironmentsPopupState(), nav);

        await state.EnsureSessionAsync();
        Assert.Equal("sess-1", state.SessionId);
        Assert.True(state.Available);
        Assert.False(state.Connected);

        // Agent connects via SSE status event.
        await state.OnBridgeEvent(JsonSerializer.Serialize(new AgentBrowserEventDto(AgentBrowserEventTypes.Status, Connected: true, AgentLabel: "Antigravity"), Json));
        Assert.True(state.Connected);
        Assert.Equal("Antigravity", state.AgentLabel);

        // User sends a message -> Busy becomes true and POST /messages fires.
        await state.SendAsync("Why is B42 slow?");
        Assert.True(state.Busy);
        Assert.Equal("t_1", state.ActiveTurnId);
        Assert.Single(state.Entries);
        Assert.Contains(calls, c => c.Method == "POST" && c.Path == "/api/agent/sessions/sess-1/messages");

        // Agent replies over SSE -> Busy clears and entry with buttons appears.
        await state.OnBridgeEvent(JsonSerializer.Serialize(new AgentBrowserEventDto(
            AgentBrowserEventTypes.Reply,
            TurnId: "t_1",
            Text: "Step 3 waited on Postgres.",
            Buttons: [new AgentActionButtonDto("b1", "Re-run 2x")],
            Done: true), Json));
        Assert.False(state.Busy);
        Assert.Equal(2, state.Entries.Count);
        Assert.Single(state.Entries[1].Buttons!);

        // Agent navigates while FollowAgent=true -> NavigationManager moves.
        await state.OnBridgeEvent(JsonSerializer.Serialize(new AgentBrowserEventDto(AgentBrowserEventTypes.Navigate, CommandId: "cmd1", Url: "/calls"), Json));
        Assert.EndsWith("/calls", nav.Uri);

        // When FollowAgent=false -> adds a clickable jump entry instead of navigating.
        state.ToggleFollowAgent();
        await state.OnBridgeEvent(JsonSerializer.Serialize(new AgentBrowserEventDto(AgentBrowserEventTypes.Navigate, CommandId: "cmd2", Url: "/logs"), Json));
        Assert.EndsWith("/calls", nav.Uri);
        Assert.Equal("logs", state.Entries[^1].JumpUrl);

        // Stop cancels active turn.
        await state.SendAsync("Check all bees");
        Assert.True(state.Busy);
        await state.StopAsync();
        Assert.False(state.Busy);
        Assert.Contains(calls, c => c.Method == "POST" && c.Path == "/api/agent/sessions/sess-1/cancel");
    }

    private static HttpResponseMessage JsonOk(object payload) =>
        new(HttpStatusCode.OK) { Content = JsonContent.Create(payload, options: Json) };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> fn) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(fn(request));
    }

    private sealed class TestNav : NavigationManager
    {
        public TestNav(string baseUri) => Initialize(baseUri, baseUri);
        protected override void NavigateToCore(string uri, bool forceLoad) => Uri = ToAbsoluteUri(uri).ToString();
    }

    private sealed class NoOpJsRuntime : IJSRuntime
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => ValueTask.FromResult(default(TValue)!);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) => ValueTask.FromResult(default(TValue)!);
    }
}
