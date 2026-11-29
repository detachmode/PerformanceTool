using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;

namespace Beesharp.Services;

/// <summary>
/// Multi-user, token-scoped session hub for the harness-agnostic agent bridge (brain 0076).
/// Manages browser SSE subscriptions, agent CLI long-poll event queues, cooperative <c>turnId</c>
/// cancellation, UI command acknowledgements, and cached screen snapshots.
/// </summary>
public sealed class AgentBridgeHub
{
    private const int MaxSessions = 100;
    private const int MaxEventsPerSession = 200;
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromHours(4);

    private readonly ConcurrentDictionary<string, BridgeSession> sessions = new(StringComparer.Ordinal);
    private string? localDefaultSessionId;
    private readonly Lock localLock = new();

    /// <summary>Creates a new isolated agent session with a 256-bit random bearer token.</summary>
    public AgentSessionCreatedDto CreateSession(string? label = null, bool readOnly = false)
    {
        PruneExpired();
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var session = new BridgeSession(id, token, readOnly, label);
        sessions[id] = session;
        return new AgentSessionCreatedDto(id, token, readOnly, session.Connected, session.AgentLabel, session.CreatedUtc);
    }

    /// <summary>
    /// Gets or creates the convenience default session for <c>localhost</c> solo development,
    /// so browser and local CLI can auto-pair without copy-pasting tokens.
    /// </summary>
    public AgentSessionCreatedDto GetOrCreateLocalSession()
    {
        lock (localLock)
        {
            if (localDefaultSessionId is { } existingId && sessions.TryGetValue(existingId, out var existing))
            {
                existing.Touch();
                return new AgentSessionCreatedDto(existing.Id, existing.Token, existing.ReadOnly, existing.Connected, existing.AgentLabel, existing.CreatedUtc);
            }

            var created = CreateSession(readOnly: false);
            localDefaultSessionId = created.SessionId;
            return created;
        }
    }

    /// <summary>Validates that <paramref name="sessionId"/> exists and <paramref name="token"/> matches in constant time.</summary>
    public bool TryAuthorize(string sessionId, string? token, out BridgeSession? session)
    {
        session = null;
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(token)) return false;
        if (!sessions.TryGetValue(sessionId, out var found)) return false;
        var expected = Encoding.UTF8.GetBytes(found.Token);
        var actual = Encoding.UTF8.GetBytes(token);
        if (expected.Length != actual.Length || !CryptographicOperations.FixedTimeEquals(expected, actual))
            return false;
        found.Touch();
        session = found;
        return true;
    }

    /// <summary>Marks the agent CLI as connected to the session and broadcasts status to browser tabs.</summary>
    public AgentSessionStatusDto ConnectAgent(BridgeSession session, string? label)
    {
        var status = session.SetConnected(true, string.IsNullOrWhiteSpace(label) ? "CLI agent" : label.Trim());
        session.BroadcastBrowser(new AgentBrowserEventDto(AgentBrowserEventTypes.Status, Connected: true, AgentLabel: status.AgentLabel));
        return status;
    }

    /// <summary>Marks the agent CLI as disconnected and broadcasts status to browser tabs.</summary>
    public AgentSessionStatusDto DisconnectAgent(BridgeSession session)
    {
        var status = session.SetConnected(false, null);
        session.BroadcastBrowser(new AgentBrowserEventDto(AgentBrowserEventTypes.Status, Connected: false, AgentLabel: null));
        return status;
    }

    /// <summary>Deletes a session and closes all browser streams attached to it.</summary>
    public bool DeleteSession(string sessionId)
    {
        if (!sessions.TryRemove(sessionId, out var removed)) return false;
        removed.CloseAllStreams();
        lock (localLock)
        {
            if (localDefaultSessionId == sessionId) localDefaultSessionId = null;
        }
        return true;
    }

    /// <summary>Queues a browser chat message or action button click for the connected agent CLI.</summary>
    public AgentUserMessageResponse PostBrowserMessage(BridgeSession session, AgentUserMessageRequest req)
    {
        var text = (req.Text ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException("Message text is required.");
        if (req.Context is { } ctx) session.SetScreen(ctx);
        var type = string.IsNullOrWhiteSpace(req.ActionId) ? AgentEventTypes.Message : AgentEventTypes.Action;
        return session.EnqueueBrowserEvent(type, text, req.ActionId, req.Context);
    }

    /// <summary>Cooperatively cancels the active (or specified) turn and broadcasts cancel to browser tabs.</summary>
    public AgentCancelResponse CancelTurn(BridgeSession session, string? turnId)
    {
        var res = session.CancelTurn(turnId);
        if (res.Canceled)
            session.BroadcastBrowser(new AgentBrowserEventDto(AgentBrowserEventTypes.Cancel, TurnId: res.TurnId));
        return res;
    }

    /// <summary>Long-polls for browser events with sequence greater than <paramref name="afterSeq"/>.</summary>
    public async Task<AgentEventsResponse> WaitForEventsAsync(BridgeSession session, long afterSeq, int waitSeconds, CancellationToken ct)
    {
        var res = await session.WaitForEventsAsync(afterSeq, Math.Clamp(waitSeconds, 0, 120), ct);
        if (res.Events.Any(e => e.Type is AgentEventTypes.Message or AgentEventTypes.Action) && !res.Canceled)
        {
            var who = string.IsNullOrWhiteSpace(session.AgentLabel) ? "agent" : session.AgentLabel;
            session.BroadcastBrowser(new AgentBrowserEventDto(
                AgentBrowserEventTypes.Progress,
                TurnId: res.ActiveTurnId,
                Text: $"Received by {who} — working…"));
        }
        return res;
    }

    /// <summary>Broadcasts a live progress line (e.g. <c>Checking B67 trace…</c>) to browser tabs.</summary>
    public bool PostProgress(BridgeSession session, AgentProgressRequest req)
    {
        if (session.IsTurnCanceled(req.TurnId)) return false;
        var msg = (req.Message ?? "").Trim();
        if (msg.Length == 0) return false;
        session.BroadcastBrowser(new AgentBrowserEventDto(AgentBrowserEventTypes.Progress, TurnId: req.TurnId, Text: msg));
        return true;
    }

    /// <summary>Posts an agent reply (text + view cards + action buttons) to browser tabs, rejecting canceled turns.</summary>
    public AgentReplyResponse PostAgentReply(BridgeSession session, AgentReplyRequest req, IReadOnlyList<ViewItemDto> resolvedCards)
    {
        var check = session.CheckAndCompleteTurn(req.TurnId, req.Done);
        if (check.Canceled)
            return new AgentReplyResponse(false, true, check.EffectiveTurnId, check.PendingEvents, "Turn was canceled by the user in the browser.");

        var ev = new AgentBrowserEventDto(
            AgentBrowserEventTypes.Reply,
            TurnId: check.EffectiveTurnId,
            Text: req.Text,
            Cards: resolvedCards.Count > 0 ? resolvedCards : null,
            Buttons: req.Buttons is { Count: > 0 } ? req.Buttons : null,
            Changed: req.Changed is { Count: > 0 } ? req.Changed : null,
            Done: req.Done);
        session.AppendHistory(new AgentTranscriptEntryDto(false, req.Text, ev.Cards, ev.Buttons, ev.Changed, DateTimeOffset.UtcNow));
        session.BroadcastBrowser(ev);

        return new AgentReplyResponse(true, false, check.EffectiveTurnId, check.PendingEvents);
    }

    /// <summary>Dispatches a <c>navigate</c> or <c>highlight</c> UI command to browser tabs and waits briefly for an ack.</summary>
    public async Task<AgentUiCommandResponse> PostUiCommandAsync(BridgeSession session, AgentUiCommandRequest req, CancellationToken ct)
    {
        var kind = (req.Kind ?? "").Trim().ToLowerInvariant();
        if (kind is not (AgentUiCommandKinds.Navigate or AgentUiCommandKinds.Highlight))
            return new AgentUiCommandResponse(false, false, false, Error: "Kind must be 'navigate' or 'highlight'.");

        if (session.IsTurnCanceled(req.TurnId))
            return new AgentUiCommandResponse(false, true, false, Error: "Turn was canceled by the user in the browser.");

        var commandId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
        var waitTask = session.RegisterUiAck(commandId);
        var hasBrowser = session.HasBrowserSubscribers;

        var ev = kind == AgentUiCommandKinds.Navigate
            ? new AgentBrowserEventDto(AgentBrowserEventTypes.Navigate, CommandId: commandId, TurnId: req.TurnId, Url: req.Url, RunId: req.RunId)
            : new AgentBrowserEventDto(AgentBrowserEventTypes.Highlight, CommandId: commandId, TurnId: req.TurnId, Target: req.Target, Label: req.Label, DurationMs: req.DurationMs ?? 5000, Open: req.Open, Body: req.Body, RunId: req.RunId);

        session.BroadcastBrowser(ev);

        if (!hasBrowser)
        {
            session.ClearUiAck(commandId);
            return new AgentUiCommandResponse(true, false, false, session.GetScreen()?.Page);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));
        try
        {
            var ack = await waitTask.WaitAsync(timeoutCts.Token);
            return new AgentUiCommandResponse(true, false, ack.Found, ack.Page);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            session.ClearUiAck(commandId);
            return new AgentUiCommandResponse(true, false, false, session.GetScreen()?.Page);
        }
    }

    /// <summary>Completes a pending UI command acknowledgement from the browser.</summary>
    public bool AckUiCommand(BridgeSession session, AgentUiAckRequest ack) => session.CompleteUiAck(ack);

    /// <summary>Updates the cached screen snapshot reported by the browser.</summary>
    public void UpdateScreen(BridgeSession session, AgentUiContextDto screen) => session.SetScreen(screen);

    /// <summary>Requests a fresh screen snapshot from the browser (or returns the latest cached snapshot).</summary>
    public async Task<AgentUiContextDto?> GetScreenAsync(BridgeSession session, CancellationToken ct)
    {
        if (!session.HasBrowserSubscribers) return session.GetScreen();
        var waitTask = session.RegisterScreenWaiter();
        session.BroadcastBrowser(new AgentBrowserEventDto(AgentBrowserEventTypes.ScreenRequest));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
        try
        {
            return await waitTask.WaitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return session.GetScreen();
        }
    }

    /// <summary>Subscribes a browser tab to the session's SSE event stream.</summary>
    public async IAsyncEnumerable<AgentBrowserEventDto> SubscribeBrowserAsync(BridgeSession session, [EnumeratorCancellation] CancellationToken ct)
    {
        var (subId, reader) = session.AddBrowserSubscriber();
        try
        {
            var status = session.GetStatus();
            yield return new AgentBrowserEventDto(AgentBrowserEventTypes.Status, Connected: status.Connected, AgentLabel: status.AgentLabel);

            await foreach (var ev in reader.ReadAllAsync(ct))
                yield return ev;
        }
        finally
        {
            session.RemoveBrowserSubscriber(subId);
        }
    }

    private void PruneExpired()
    {
        var cutoff = DateTimeOffset.UtcNow - IdleTimeout;
        foreach (var (id, s) in sessions)
        {
            if (s.LastActivityUtc < cutoff) DeleteSession(id);
        }
        while (sessions.Count >= MaxSessions)
        {
            var oldest = sessions.Values.OrderBy(s => s.LastActivityUtc).FirstOrDefault();
            if (oldest is null || !DeleteSession(oldest.Id)) break;
        }
    }

    /// <summary>Mutable state for one isolated agent session.</summary>
    public sealed class BridgeSession
    {
        private const int MaxHistory = 100;
        private readonly Lock sync = new();
        private readonly List<AgentEventDto> events = [];
        private readonly List<AgentTranscriptEntryDto> history = [];
        private readonly HashSet<string> canceledTurns = new(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<Guid, Channel<AgentBrowserEventDto>> browserSubscribers = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<AgentUiAckRequest>> pendingAcks = new(StringComparer.Ordinal);
        private TaskCompletionSource<bool> eventSignal = NewSignal();
        private TaskCompletionSource<AgentUiContextDto>? screenWaiter;
        private long nextSeq;
        private long turnStartSeq;
        private string? activeTurnId;
        private AgentUiContextDto? lastScreen;

        internal BridgeSession(string id, string token, bool readOnly, string? label)
        {
            Id = id;
            Token = token;
            ReadOnly = readOnly;
            AgentLabel = label;
            CreatedUtc = DateTimeOffset.UtcNow;
            LastActivityUtc = CreatedUtc;
        }

        /// <summary>Unique session identifier.</summary>
        public string Id { get; }

        /// <summary>Secret bearer token.</summary>
        public string Token { get; }

        /// <summary>Whether this session is read-only.</summary>
        public bool ReadOnly { get; }

        /// <summary>Whether an agent CLI is currently connected.</summary>
        public bool Connected { get; private set; }

        /// <summary>Display label of the connected harness.</summary>
        public string? AgentLabel { get; private set; }

        /// <summary>UTC creation timestamp.</summary>
        public DateTimeOffset CreatedUtc { get; }

        /// <summary>UTC timestamp of last activity.</summary>
        public DateTimeOffset LastActivityUtc { get; private set; }

        internal bool HasBrowserSubscribers => !browserSubscribers.IsEmpty;

        internal void Touch() => LastActivityUtc = DateTimeOffset.UtcNow;

        /// <summary>Returns the current session status snapshot.</summary>
        public AgentSessionStatusDto GetStatus()
        {
            lock (sync)
                return new AgentSessionStatusDto(Id, Connected, AgentLabel, ReadOnly, activeTurnId, LastActivityUtc);
        }

        internal AgentSessionStatusDto SetConnected(bool connected, string? label)
        {
            lock (sync)
            {
                Connected = connected;
                AgentLabel = connected ? label : null;
                if (!connected) activeTurnId = null;
                Touch();
                return new AgentSessionStatusDto(Id, Connected, AgentLabel, ReadOnly, activeTurnId, LastActivityUtc);
            }
        }

        internal AgentUserMessageResponse EnqueueBrowserEvent(string type, string text, string? actionId, AgentUiContextDto? context)
        {
            lock (sync)
            {
                var seq = ++nextSeq;
                var turnId = activeTurnId ?? NewTurnId();
                if (activeTurnId is null)
                {
                    activeTurnId = turnId;
                    turnStartSeq = seq;
                }
                AddEventLocked(new AgentEventDto(seq, type, turnId, DateTimeOffset.UtcNow, text, actionId, context));
                AppendHistoryLocked(new AgentTranscriptEntryDto(true, text, TimestampUtc: DateTimeOffset.UtcNow));
                Touch();
                return new AgentUserMessageResponse(turnId, seq, true);
            }
        }

        /// <summary>Returns a snapshot of the session's chat transcript so reloaded or newly paired tabs restore prior messages.</summary>
        public IReadOnlyList<AgentTranscriptEntryDto> GetHistory()
        {
            lock (sync) return history.ToList();
        }

        internal void AppendHistory(AgentTranscriptEntryDto entry)
        {
            lock (sync) AppendHistoryLocked(entry);
        }

        private void AppendHistoryLocked(AgentTranscriptEntryDto entry)
        {
            history.Add(entry);
            if (history.Count > MaxHistory)
                history.RemoveRange(0, history.Count - MaxHistory);
        }

        internal AgentCancelResponse CancelTurn(string? requestedTurnId)
        {
            lock (sync)
            {
                var target = string.IsNullOrWhiteSpace(requestedTurnId) ? activeTurnId : requestedTurnId;
                if (string.IsNullOrWhiteSpace(target)) return new AgentCancelResponse(false, null);
                canceledTurns.Add(target);
                if (string.Equals(activeTurnId, target, StringComparison.Ordinal))
                    activeTurnId = null;
                var seq = ++nextSeq;
                AddEventLocked(new AgentEventDto(seq, AgentEventTypes.Cancel, target, DateTimeOffset.UtcNow));
                Touch();
                return new AgentCancelResponse(true, target);
            }
        }

        internal bool IsTurnCanceled(string? turnId)
        {
            if (string.IsNullOrWhiteSpace(turnId)) return false;
            lock (sync) return canceledTurns.Contains(turnId);
        }

        internal (bool Canceled, string? EffectiveTurnId, IReadOnlyList<AgentEventDto> PendingEvents) CheckAndCompleteTurn(string? turnId, bool done)
        {
            lock (sync)
            {
                var effective = string.IsNullOrWhiteSpace(turnId) ? activeTurnId : turnId;
                var canceled = !string.IsNullOrWhiteSpace(effective) && canceledTurns.Contains(effective);
                var pending = events.Where(e => e.Seq > turnStartSeq && e.Type != AgentEventTypes.Cancel).ToList();
                if (!canceled && done && (string.IsNullOrWhiteSpace(effective) || string.Equals(activeTurnId, effective, StringComparison.Ordinal)))
                {
                    activeTurnId = null;
                    turnStartSeq = nextSeq;
                }
                Touch();
                return (canceled, effective, pending);
            }
        }

        internal async Task<AgentEventsResponse> WaitForEventsAsync(long afterSeq, int waitSeconds, CancellationToken ct)
        {
            Task<bool> waitTask;
            lock (sync)
            {
                var immediate = SnapshotEventsLocked(afterSeq);
                if (immediate.Events.Count > 0 || waitSeconds <= 0)
                    return immediate;
                waitTask = eventSignal.Task;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(waitSeconds));
            try
            {
                await waitTask.WaitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Normal long-poll timeout: return empty event list.
            }

            lock (sync)
                return SnapshotEventsLocked(afterSeq);
        }

        private AgentEventsResponse SnapshotEventsLocked(long afterSeq)
        {
            var matched = events.Where(e => e.Seq > afterSeq).ToList();
            var isCanceled = activeTurnId is { } tid && canceledTurns.Contains(tid);
            return new AgentEventsResponse(matched, nextSeq, activeTurnId, isCanceled);
        }

        private void AddEventLocked(AgentEventDto ev)
        {
            events.Add(ev);
            if (events.Count > MaxEventsPerSession)
                events.RemoveRange(0, events.Count - MaxEventsPerSession);
            var prev = eventSignal;
            eventSignal = NewSignal();
            prev.TrySetResult(true);
        }

        internal (Guid SubId, ChannelReader<AgentBrowserEventDto> Reader) AddBrowserSubscriber()
        {
            var id = Guid.NewGuid();
            var ch = Channel.CreateBounded<AgentBrowserEventDto>(new BoundedChannelOptions(64)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.DropOldest,
            });
            browserSubscribers[id] = ch;
            return (id, ch.Reader);
        }

        internal void RemoveBrowserSubscriber(Guid subId)
        {
            if (browserSubscribers.TryRemove(subId, out var ch))
                ch.Writer.TryComplete();
        }

        internal void BroadcastBrowser(AgentBrowserEventDto ev)
        {
            foreach (var ch in browserSubscribers.Values)
                ch.Writer.TryWrite(ev);
        }

        internal void CloseAllStreams()
        {
            foreach (var (id, ch) in browserSubscribers)
            {
                if (browserSubscribers.TryRemove(id, out _))
                    ch.Writer.TryComplete();
            }
        }

        internal Task<AgentUiAckRequest> RegisterUiAck(string commandId)
        {
            var tcs = new TaskCompletionSource<AgentUiAckRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            pendingAcks[commandId] = tcs;
            return tcs.Task;
        }

        internal bool CompleteUiAck(AgentUiAckRequest ack)
        {
            if (!pendingAcks.TryRemove(ack.CommandId, out var tcs)) return false;
            tcs.TrySetResult(ack);
            return true;
        }

        internal void ClearUiAck(string commandId) => pendingAcks.TryRemove(commandId, out _);

        internal void SetScreen(AgentUiContextDto screen)
        {
            TaskCompletionSource<AgentUiContextDto>? waiter;
            lock (sync)
            {
                lastScreen = screen;
                waiter = screenWaiter;
                screenWaiter = null;
                Touch();
            }
            waiter?.TrySetResult(screen);
        }

        internal AgentUiContextDto? GetScreen()
        {
            lock (sync) return lastScreen;
        }

        internal Task<AgentUiContextDto> RegisterScreenWaiter()
        {
            lock (sync)
            {
                screenWaiter ??= new TaskCompletionSource<AgentUiContextDto>(TaskCreationOptions.RunContinuationsAsynchronously);
                return screenWaiter.Task;
            }
        }

        private static string NewTurnId() => "t_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));

        private static TaskCompletionSource<bool> NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
