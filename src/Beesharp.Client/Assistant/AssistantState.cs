using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Beesharp.Client.Calls;
using Beesharp.Client.Chart;
using Beesharp.Client.Data;
using Beesharp.Client.Environments;
using Beesharp.Client.Logs;
using Beesharp.Client.Runs;

namespace Beesharp.Client.Assistant;

/// <summary>One entry of the transcript: a user message, or an agent reply (prose, cards, clickable action buttons, or a jump link).</summary>
public sealed record ChatEntry(
    bool FromUser,
    string? Text,
    IReadOnlyList<AssistantItemDto> Items,
    string? Error = null,
    IReadOnlyList<string>? Changed = null,
    IReadOnlyList<AgentActionButtonDto>? Buttons = null,
    string? JumpUrl = null);

/// <summary>A set of bees to open in the popup chart (brain 0049). Sequences and entries are 0-based, like the server's data.</summary>
public sealed record BeeSetRequest(
    string Title,
    string RunId,
    IReadOnlyList<int>? Sequences,
    int? Entry,
    string? Outcome,
    int? InitialBee,
    IReadOnlyDictionary<int, string>? Notes,
    string? Show = null);

/// <summary>Log lines to list full screen when the Logs page cannot show the card's filter.</summary>
public sealed record LogsFullRequest(string Title, string RunId, ViewQueryDto Query);

/// <summary>
/// State of the harness-agnostic agent bridge side panel (brain 0076): token-scoped session pairing,
/// live SSE stream from the server, non-blocking browser messages with UI context, cooperative Stop,
/// clickable action buttons, and semantic <c>data-ui-target</c> navigation/spotlighting.
/// </summary>
public sealed class AssistantState : IDisposable
{
    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly AssistantClient client;
    private readonly DataModeState mode;
    private readonly ApiRunSource api;
    private readonly ApiEnvironmentSource environments;
    private readonly ScriptApiClient scripts;
    private readonly LogsLinks logs;
    private readonly CallsLinks calls;
    private readonly EnvironmentsPopupState environmentsPopup;
    private readonly NavigationManager nav;
    private readonly IJSRuntime? js;

    private IJSObjectReference? jsModule;
    private IJSObjectReference? streamHandle;
    private DotNetObjectReference<AssistantState>? selfRef;
    private bool initializing;

    private sealed record StoredSession(string SessionId, string Token);

    public AssistantState(
        AssistantClient client,
        DataModeState mode,
        ApiRunSource api,
        ApiEnvironmentSource environments,
        ScriptApiClient scripts,
        LogsLinks logs,
        CallsLinks calls,
        EnvironmentsPopupState environmentsPopup,
        NavigationManager nav,
        IJSRuntime? js = null)
    {
        this.client = client;
        this.mode = mode;
        this.api = api;
        this.environments = environments;
        this.scripts = scripts;
        this.logs = logs;
        this.calls = calls;
        this.environmentsPopup = environmentsPopup;
        this.nav = nav;
        this.js = js;
        mode.Changed += OnModeChanged;
        api.Changed += OnApiChanged;
        if (!mode.IsFakeMode) _ = EnsureSessionAsync();
    }

    public event Action? Changed;

    /// <summary>The Agent button shows in Live mode whenever the server is reachable (hidden in Fake mode).</summary>
    public bool Available => !mode.IsFakeMode && (SessionId is not null || api.IsServerReachable);

    /// <summary>Whether an external harness CLI is currently attached to this browser's session.</summary>
    public bool Connected { get; private set; }

    /// <summary>Display label of the connected harness (e.g. <c>Antigravity</c> or <c>VS Code</c>).</summary>
    public string? AgentLabel { get; private set; }

    /// <summary>Whether this session is read-only.</summary>
    public bool ReadOnly { get; private set; }

    /// <summary>Whether the side panel is currently open.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>Whether the agent is currently working on an active turn.</summary>
    public bool Busy { get; private set; }

    /// <summary>Live progress line shown next to the thinking dots (e.g. Sent → Received by Antigravity → Checking trace…).</summary>
    public string? ProgressText { get; private set; }

    /// <summary>When true, agent <c>navigate</c> commands move the browser automatically; when false, they show a clickable jump chip.</summary>
    public bool FollowAgent { get; set; } = true;

    /// <summary>On mobile viewports, expands the compact chat popup to full screen.</summary>
    public bool IsExpanded { get; private set; }

    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        Changed?.Invoke();
    }

    /// <summary>Current session identifier, if paired.</summary>
    public string? SessionId { get; private set; }

    /// <summary>Current session bearer token, if paired.</summary>
    public string? Token { get; private set; }

    /// <summary>Active turn identifier while waiting for a reply.</summary>
    public string? ActiveTurnId { get; private set; }

    /// <summary>Conversation transcript rendered in <see cref="AssistantPanel"/>.</summary>
    public List<ChatEntry> Entries { get; } = [];

    /// <summary>Copyable CLI command to connect any harness to this browser session.</summary>
    public string ConnectCommand
    {
        get
        {
            var origin = GetOrigin();
            if (IsLocalOrigin(origin)) return $"beesharp agent connect {origin}";
            if (SessionId is not null && Token is not null)
                return $"beesharp agent connect {origin} --session {SessionId} --token {Token}";
            return $"beesharp agent connect {origin}";
        }
    }

    /// <summary>The bee set the popup chart should show (null = closed), and the full-screen log list.</summary>
    public BeeSetRequest? BeeSet { get; private set; }
    public int BeeSetVersion { get; private set; }
    public LogsFullRequest? FullLogs { get; private set; }

    /// <summary>Ensures this browser tab has a paired session (from join URL, sessionStorage, localhost auto-pair, or new session).</summary>
    public async Task EnsureSessionAsync()
    {
        if (mode.IsFakeMode || initializing) return;
        initializing = true;
        try
        {
            // 1. Check one-click join link: ?agentSession=<id>&agentToken=<token>
            if (TryReadJoinLink(out var joinId, out var joinToken))
            {
                var st = await client.GetSessionStatusAsync(joinId, joinToken);
                if (st is not null)
                {
                    await AttachSessionAsync(joinId, joinToken, st.Connected, st.AgentLabel, st.ReadOnly);
                    StripJoinLinkFromUrl();
                    return;
                }
            }

            // 2. Restore from sessionStorage if still valid on the server.
            var stored = await LoadStoredSessionAsync();
            if (stored is not null)
            {
                var st = await client.GetSessionStatusAsync(stored.SessionId, stored.Token);
                if (st is not null)
                {
                    await AttachSessionAsync(stored.SessionId, stored.Token, st.Connected, st.AgentLabel, st.ReadOnly);
                    return;
                }
                await ClearStoredSessionAsync();
            }

            // 3. Localhost auto-pair, or create an isolated token-scoped session on remote servers.
            var created = await client.GetOrCreateLocalSessionAsync() ?? await client.CreateSessionAsync();
            if (created is not null)
                await AttachSessionAsync(created.SessionId, created.Token, created.Connected, created.AgentLabel, created.ReadOnly);
        }
        finally
        {
            initializing = false;
            Changed?.Invoke();
        }
    }

    /// <summary>Creates a fresh isolated session (drops the previous one) and resets the transcript.</summary>
    public async Task NewSessionAsync()
    {
        await CloseStreamAsync();
        if (SessionId is { } oldId && Token is { } oldToken)
            _ = client.DeleteSessionAsync(oldId, oldToken);
        SessionId = null;
        Token = null;
        Connected = false;
        AgentLabel = null;
        ActiveTurnId = null;
        Busy = false;
        Entries.Clear();
        await ClearStoredSessionAsync();

        var created = await client.CreateSessionAsync();
        if (created is not null)
            await AttachSessionAsync(created.SessionId, created.Token, created.Connected, created.AgentLabel, created.ReadOnly);
        Changed?.Invoke();
    }

    public void ToggleFollowAgent()
    {
        FollowAgent = !FollowAgent;
        Changed?.Invoke();
    }

    private void OnModeChanged()
    {
        if (mode.IsFakeMode)
        {
            IsOpen = false;
            _ = CloseStreamAsync();
            Changed?.Invoke();
        }
        else _ = EnsureSessionAsync();
    }

    private void OnApiChanged()
    {
        if (!mode.IsFakeMode && api.IsServerReachable && SessionId is null && !initializing)
            _ = EnsureSessionAsync();
    }

    public void Toggle()
    {
        if (!Available) return;
        IsOpen = !IsOpen;
        if (IsOpen && SessionId is null) _ = EnsureSessionAsync();
        Changed?.Invoke();
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        Changed?.Invoke();
    }

    /// <summary>On narrow viewports, auto-close the agent popup when navigating so the destination page and highlights are unobstructed.</summary>
    public async Task CloseIfMobileAsync()
    {
        if (!IsOpen || js is null) return;
        var mod = await GetModuleAsync();
        if (mod is null) return;
        try
        {
            if (await mod.InvokeAsync<bool>("isMobile")) Close();
        }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    /// <summary>Sends a chat message (or card action button click) to the connected harness, never blocking mid-turn corrections.</summary>
    public async Task SendAsync(string text, string? actionId = null)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (SessionId is null || Token is null)
        {
            await EnsureSessionAsync();
            if (SessionId is null || Token is null) return;
        }

        Entries.Add(new ChatEntry(true, text, []));
        Busy = true;
        ProgressText = $"Sent to {AgentLabel ?? "agent"} — waiting for pickup…";
        Changed?.Invoke();

        try
        {
            var ctx = await BuildContextAsync();
            var resp = await client.SendMessageAsync(SessionId, Token, new AgentUserMessageRequest(text, actionId, ctx));
            ActiveTurnId = resp.TurnId;
        }
        catch (AssistantException ex)
        {
            Busy = false;
            Entries.Add(new ChatEntry(false, null, [], ex.Message));
        }
        finally
        {
            Changed?.Invoke();
        }
    }

    /// <summary>Sends a structured card action button click back to the connected harness.</summary>
    public Task SendActionAsync(AgentActionButtonDto button) => SendAsync(button.Label, button.Id);

    /// <summary>Cooperatively stops the active turn immediately in the UI and signals the agent CLI.</summary>
    public async Task StopAsync()
    {
        if (SessionId is null || Token is null) return;
        var turn = ActiveTurnId;
        Busy = false;
        ActiveTurnId = null;
        ProgressText = null;
        Changed?.Invoke();
        await client.CancelTurnAsync(SessionId, Token, turn);
    }

    /// <summary>Called from <c>assistant.js</c> whenever an SSE event arrives on <c>/api/agent/sessions/{id}/stream</c>.</summary>
    [JSInvokable]
    public async Task OnBridgeEvent(string json)
    {
        AgentBrowserEventDto? ev;
        try { ev = JsonSerializer.Deserialize<AgentBrowserEventDto>(json, JsonOpts); }
        catch (JsonException) { return; }
        if (ev is null) return;

        switch (ev.Type)
        {
            case AgentBrowserEventTypes.Status:
                Connected = ev.Connected ?? false;
                AgentLabel = ev.AgentLabel;
                if (!Connected)
                {
                    Busy = false;
                    ActiveTurnId = null;
                    ProgressText = null;
                }
                Changed?.Invoke();
                break;

            case AgentBrowserEventTypes.Progress:
                if (!string.IsNullOrWhiteSpace(ev.Text))
                {
                    Busy = true;
                    ProgressText = ev.Text;
                    Changed?.Invoke();
                }
                break;

            case AgentBrowserEventTypes.Cancel:
                Busy = false;
                ActiveTurnId = null;
                ProgressText = null;
                Changed?.Invoke();
                break;

            case AgentBrowserEventTypes.Reply:
            {
                var items = new List<AssistantItemDto>();
                if (!string.IsNullOrWhiteSpace(ev.Text))
                    items.Add(new AssistantItemDto(AssistantItemTypes.Text, Text: ev.Text));
                if (ev.Cards is { Count: > 0 })
                {
                    foreach (var card in ev.Cards)
                        items.Add(new AssistantItemDto(AssistantItemTypes.View, View: card));
                }
                Entries.Add(new ChatEntry(false, null, items, Changed: ev.Changed, Buttons: ev.Buttons));
                if (ev.Done != false)
                {
                    Busy = false;
                    ActiveTurnId = null;
                    ProgressText = null;
                }
                if (ev.Changed is { Count: > 0 })
                    await RefreshAsync(ev.Changed);
                Changed?.Invoke();
                break;
            }

            case AgentBrowserEventTypes.Navigate when !string.IsNullOrWhiteSpace(ev.Url):
            {
                if (await IsHiddenAsync()) break;
                if (!string.IsNullOrWhiteSpace(ev.RunId))
                    await EnsureRunLoadedAsync(ev.RunId);
                var targetUrl = ev.Url.TrimStart('/');
                if (FollowAgent)
                {
                    await CloseIfMobileAsync();
                    nav.NavigateTo(targetUrl);
                }
                else
                {
                    Entries.Add(new ChatEntry(false, null, [], JumpUrl: targetUrl));
                    Changed?.Invoke();
                }
                if (ev.CommandId is not null && SessionId is not null && Token is not null)
                    await client.AckUiCommandAsync(SessionId, Token, new AgentUiAckRequest(ev.CommandId, true, "/" + targetUrl));
                break;
            }

            case AgentBrowserEventTypes.Highlight when !string.IsNullOrWhiteSpace(ev.Target):
            {
                if (await IsHiddenAsync()) break;
                if (!string.IsNullOrWhiteSpace(ev.RunId))
                    await EnsureRunLoadedAsync(ev.RunId);
                var found = await HighlightInBrowserAsync(ev.Target, ev.Label, ev.Body, ev.DurationMs ?? 5000);
                if (!found && ev.Open)
                {
                    var ownerUrl = ResolveOwnerUrl(ev.Target);
                    if (ownerUrl is not null)
                    {
                        await CloseIfMobileAsync();
                        nav.NavigateTo(ownerUrl);
                        await Task.Delay(350);
                        found = await HighlightInBrowserAsync(ev.Target, ev.Label, ev.Body, ev.DurationMs ?? 5000);
                    }
                }
                if (found) await CloseIfMobileAsync();
                if (ev.CommandId is not null && SessionId is not null && Token is not null)
                {
                    var page = "/" + nav.ToBaseRelativePath(nav.Uri);
                    await client.AckUiCommandAsync(SessionId, Token, new AgentUiAckRequest(ev.CommandId, found, page));
                }
                break;
            }

            case AgentBrowserEventTypes.ScreenRequest:
            {
                if (await IsHiddenAsync()) break;
                if (SessionId is not null && Token is not null)
                {
                    var screen = await BuildContextAsync();
                    await client.ReportScreenAsync(SessionId, Token, screen);
                }
                break;
            }
        }
    }

    /// <summary>Called from <c>assistant.js</c> if the SSE stream closes permanently (e.g. session evicted after restart).</summary>
    [JSInvokable]
    public async Task OnBridgeClosed()
    {
        Connected = false;
        Busy = false;
        ActiveTurnId = null;
        SessionId = null;
        Token = null;
        await ClearStoredSessionAsync();
        Changed?.Invoke();
    }

    /// <summary>Navigates to a deferred jump chip URL.</summary>
    public async Task JumpToAsync(string url)
    {
        await CloseIfMobileAsync();
        nav.NavigateTo(url.TrimStart('/'));
    }

    private async Task AttachSessionAsync(string sessionId, string token, bool connected, string? label, bool readOnly)
    {
        SessionId = sessionId;
        Token = token;
        Connected = connected;
        AgentLabel = label;
        ReadOnly = readOnly;
        await SaveStoredSessionAsync(sessionId, token);
        if (await client.GetHistoryAsync(sessionId, token) is { Count: > 0 } history)
        {
            Entries.Clear();
            foreach (var h in history)
            {
                if (h.FromUser)
                {
                    Entries.Add(new ChatEntry(true, h.Text, []));
                }
                else
                {
                    var items = new List<AssistantItemDto>();
                    if (!string.IsNullOrWhiteSpace(h.Text))
                        items.Add(new AssistantItemDto(AssistantItemTypes.Text, Text: h.Text));
                    if (h.Cards is { Count: > 0 })
                    {
                        foreach (var card in h.Cards)
                            items.Add(new AssistantItemDto(AssistantItemTypes.View, View: card));
                    }
                    Entries.Add(new ChatEntry(false, null, items, Changed: h.Changed, Buttons: h.Buttons));
                }
            }
        }
        await OpenStreamAsync(sessionId, token);
    }

    private async Task OpenStreamAsync(string sessionId, string token)
    {
        await CloseStreamAsync();
        var mod = await GetModuleAsync();
        if (mod is null) return;
        selfRef ??= DotNetObjectReference.Create(this);
        var streamUrl = $"api/agent/sessions/{Uri.EscapeDataString(sessionId)}/stream?token={Uri.EscapeDataString(token)}";
        try { streamHandle = await mod.InvokeAsync<IJSObjectReference>("connectStream", streamUrl, selfRef); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task CloseStreamAsync()
    {
        if (streamHandle is null) return;
        var h = streamHandle;
        streamHandle = null;
        try { await h.InvokeVoidAsync("dispose"); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        try { await h.DisposeAsync(); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task<bool> IsHiddenAsync()
    {
        var mod = await GetModuleAsync();
        if (mod is null) return false;
        try { return await mod.InvokeAsync<bool>("isHidden"); }
        catch (JSDisconnectedException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private async Task<bool> HighlightInBrowserAsync(string target, string? label, string? body, int durationMs)
    {
        var mod = await GetModuleAsync();
        if (mod is null) return false;
        try { return await mod.InvokeAsync<bool>("highlightTarget", target, label, body, durationMs); }
        catch (JSDisconnectedException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private async Task<AgentUiContextDto> BuildContextAsync()
    {
        var rel = nav.ToBaseRelativePath(nav.Uri);
        var page = "/" + rel;
        var entry = ScenarioLink.IndexOf(rel) is { } idx ? idx + 1 : (int?)null;
        int? bee = null;
        string? tab = null, call = null, endpoint = null;

        var qIdx = rel.IndexOf('?');
        if (qIdx >= 0)
        {
            foreach (var part in rel[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var k = Uri.UnescapeDataString(part[..eq]);
                var v = Uri.UnescapeDataString(part[(eq + 1)..]);
                switch (k)
                {
                    case "bee" or "open" when int.TryParse(v, out var b) && b >= 1: bee = b; break;
                    case "beeTab": tab = v; break;
                    case "call": call = v; break;
                    case "endpoint": endpoint = v; break;
                }
            }
        }

        string[]? targets = null;
        var mod = await GetModuleAsync();
        if (mod is not null)
        {
            try { targets = await mod.InvokeAsync<string[]>("collectTargets", 50); }
            catch (JSDisconnectedException) { }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        return new AgentUiContextDto(page, api.CurrentRunId, entry, bee, tab, call, endpoint, targets);
    }

    private static string? ResolveOwnerUrl(string target)
    {
        var parts = target.Split(':', 3);
        return parts[0] switch
        {
            "scenario" when parts.Length >= 2 && int.TryParse(parts[1], out var n) && n >= 1 => $"scenario/{n}",
            "step" when parts.Length >= 3 && int.TryParse(parts[1], out var n) && n >= 1 => $"scenario/{n}",
            "bee" when parts.Length >= 2 && int.TryParse(parts[1], out var b) && b >= 1 => $"logs?open={b}",
            "endpoint" when parts.Length >= 2 => $"calls?endpoint={Uri.EscapeDataString(target["endpoint:".Length..])}",
            "call" when parts.Length >= 2 => $"calls?call={Uri.EscapeDataString(parts[1])}",
            "preflight" or "shutdown" => "overview",
            _ => null,
        };
    }

    private async Task<IJSObjectReference?> GetModuleAsync()
    {
        if (js is null) return null;
        if (jsModule is not null) return jsModule;
        try { jsModule = await js.InvokeAsync<IJSObjectReference>("import", "./assistant.js"); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
        return jsModule;
    }

    private async Task SaveStoredSessionAsync(string sessionId, string token)
    {
        var mod = await GetModuleAsync();
        if (mod is null) return;
        try { await mod.InvokeVoidAsync("saveSession", sessionId, token); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private async Task<StoredSession?> LoadStoredSessionAsync()
    {
        var mod = await GetModuleAsync();
        if (mod is null) return null;
        try { return await mod.InvokeAsync<StoredSession?>("loadSession"); }
        catch (JSDisconnectedException) { return null; }
        catch (ObjectDisposedException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private async Task ClearStoredSessionAsync()
    {
        var mod = await GetModuleAsync();
        if (mod is null) return;
        try { await mod.InvokeVoidAsync("clearSession"); }
        catch (JSDisconnectedException) { }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private bool TryReadJoinLink(out string sessionId, out string token)
    {
        sessionId = "";
        token = "";
        var uri = nav.Uri;
        var qIdx = uri.IndexOf('?');
        if (qIdx < 0) return false;
        foreach (var part in uri[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var k = Uri.UnescapeDataString(part[..eq]);
            var v = Uri.UnescapeDataString(part[(eq + 1)..]);
            if (k == "agentSession") sessionId = v;
            else if (k == "agentToken") token = v;
        }
        return !string.IsNullOrWhiteSpace(sessionId) && !string.IsNullOrWhiteSpace(token);
    }

    private void StripJoinLinkFromUrl()
    {
        var rel = nav.ToBaseRelativePath(nav.Uri);
        var qIdx = rel.IndexOf('?');
        if (qIdx < 0) return;
        var kept = rel[(qIdx + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !p.StartsWith("agentSession=", StringComparison.Ordinal) && !p.StartsWith("agentToken=", StringComparison.Ordinal))
            .ToList();
        var clean = kept.Count > 0 ? $"{rel[..qIdx]}?{string.Join('&', kept)}" : rel[..qIdx];
        nav.NavigateTo(clean, replace: true);
    }

    private string GetOrigin()
    {
        if (Uri.TryCreate(nav.BaseUri, UriKind.Absolute, out var uri))
            return uri.GetLeftPart(UriPartial.Authority);
        return "http://localhost:5050";
    }

    private static bool IsLocalOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && (uri.IsLoopback || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase));

    /// <summary>After a reply: refresh whatever areas the agent modified on the server.</summary>
    private async Task RefreshAsync(IReadOnlyList<string> changed)
    {
        var tasks = new List<Task>();
        if (changed.Contains(ChangedAreas.Plan) || changed.Contains(ChangedAreas.Presets)) tasks.Add(api.SyncPlanNowAsync());
        if (changed.Contains(ChangedAreas.Environments)) tasks.Add(environments.RefreshAsync());
        if (changed.Contains(ChangedAreas.Scripts) || changed.Contains(ChangedAreas.Preflights)) tasks.Add(scripts.SyncCatalogAsync());
        if (changed.Contains(ChangedAreas.Run)) tasks.Add(api.RefreshAsync());
        await Task.WhenAll(tasks);
    }

    // ---------- where chips and cards lead (brain 0029) ----------

    public async Task<bool> EnsureRunLoadedAsync(string? runId)
    {
        if (string.IsNullOrEmpty(runId) || api.CurrentRunId == runId) return true;
        if (api.IsRunning) return false;
        await api.LoadStoredRunAsync(runId);
        return api.CurrentRunId == runId;
    }

    public bool IsCurrentRun(string? runId) => !string.IsNullOrEmpty(runId) && api.CurrentRunId == runId;

    public async Task OpenLinkAsync(ChipLinkDto link)
    {
        switch (link.Target)
        {
            case "editor":
                await CloseIfMobileAsync();
                nav.NavigateTo($"?edit={Environment.TickCount64}");
                break;
            case "scripts":
                await CloseIfMobileAsync();
                nav.NavigateTo("editor");
                break;
            case "environments":
                environmentsPopup.Show();
                break;
            case "logs":
                if (link.Query is { } lq) await OpenLogsAsync("Logs", lq);
                break;
            case "calls":
                await OpenCallsAsync(link.Query ?? new ViewQueryDto());
                break;
            case "run":
                if (link.Query is { Bee: { } bee, RunId: { } runId }) OpenBees(new BeeSetRequest($"Bee B{bee}", runId, [bee - 1], null, null, bee - 1, null));
                else
                {
                    await EnsureRunLoadedAsync(link.Query?.RunId);
                    await CloseIfMobileAsync();
                    nav.NavigateTo("");
                }
                break;
        }
    }

    public async Task OpenLogsAsync(string title, ViewQueryDto query)
    {
        if (await EnsureRunLoadedAsync(query.RunId))
        {
            var filter = LogFilter.None
                .WithEntry(query.Entry is { } e ? e - 1 : null)
                .WithBee(query.Bee is { } b ? b - 1 : null)
                .WithOutcome(query.FailedBees is true ? BeeShow.Failed : query.SlowBees is true ? BeeShow.Slow : BeeShow.All)
                .WithLevels((query.Levels ?? []).Select(LogFilter.LevelName).OfType<string>())
                .WithSearch(query.Search);
            logs.Show(filter);
            return;
        }
        if (query.RunId is { } id)
        {
            FullLogs = new LogsFullRequest(title, id, query);
            Changed?.Invoke();
        }
    }

    public void CloseFullLogs()
    {
        FullLogs = null;
        Changed?.Invoke();
    }

    public void OpenBees(BeeSetRequest request)
    {
        BeeSet = request;
        BeeSetVersion++;
        Changed?.Invoke();
    }

    public void CloseBees()
    {
        BeeSet = null;
        Changed?.Invoke();
    }

    public async Task OpenCallsAsync(ViewQueryDto query)
    {
        await EnsureRunLoadedAsync(query.RunId);
        await CloseIfMobileAsync();
        var outcome = query.Outcome?.Trim().ToLowerInvariant() switch
        {
            "failed" => BeeShow.Failed,
            "slow" => BeeShow.Slow,
            _ => BeeShow.All,
        };
        var filter = CallsFilter.None
            .WithEndpoint(query.Endpoint)
            .WithEntry(query.Entry is { } e && e >= 1 ? e - 1 : null)
            .WithOutcome(outcome)
            .WithMinMs(query.MinMs)
            .WithSearch(query.Search);
        calls.Show(filter);
    }

    public async Task OpenBeeLogsAsync(string runId, int sequence)
    {
        if (await EnsureRunLoadedAsync(runId)) logs.Show(null, sequence);
    }

    public void Dispose()
    {
        mode.Changed -= OnModeChanged;
        api.Changed -= OnApiChanged;
        _ = CloseStreamAsync();
        selfRef?.Dispose();
    }
}
