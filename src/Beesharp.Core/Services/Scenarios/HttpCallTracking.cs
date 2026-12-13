using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using Beesharp.Services.Tracing;

namespace Beesharp.Services.Scenarios;

/// <summary>Per-request options attached to <see cref="HttpRequestMessage"/> for call naming, thresholds and deduplication.</summary>
public static class HttpRequestCallExtensions
{
    internal static readonly HttpRequestOptionsKey<string> CallNameKey = new("Beesharp.CallName");
    internal static readonly HttpRequestOptionsKey<string> CallTagKey = new("Beesharp.CallTag");
    internal static readonly HttpRequestOptionsKey<double> SlowThresholdMsKey = new("Beesharp.SlowThresholdMs");
    internal static readonly HttpRequestOptionsKey<bool> RecordedKey = new("Beesharp.CallRecorded");
    internal static readonly HttpRequestOptionsKey<bool> TimingSplitKey = new("Beesharp.MeasureTimingSplit");

    /// <summary>Overrides the auto-detected call/endpoint name for this HTTP request (brain 0013, 0060).</summary>
    /// <param name="request">The outgoing HTTP request message.</param>
    /// <param name="name">The custom call or endpoint name to associate with the request.</param>
    /// <returns>The same <see cref="HttpRequestMessage"/> instance for fluent chaining.</returns>
    public static HttpRequestMessage AsCall(this HttpRequestMessage request, string name)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        request.Options.Set(CallNameKey, name.Trim());
        return request;
    }

    /// <summary>
    /// Appends a <c>[tag]</c> suffix to the recorded endpoint and call name for this HTTP request,
    /// distinguishing different payload actions hitting the same endpoint while keeping auto-normalization intact.
    /// </summary>
    /// <param name="request">The outgoing HTTP request message.</param>
    /// <param name="tag">The non-empty tag label to append as <c>[tag]</c>.</param>
    /// <returns>The same <see cref="HttpRequestMessage"/> instance for fluent chaining.</returns>
    public static HttpRequestMessage WithCallTag(this HttpRequestMessage request, string tag)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(tag);
        request.Options.Set(CallTagKey, tag.Trim());
        return request;
    }

    /// <summary>Sets an explicit slow threshold for this single HTTP request, overriding scenario rules and <c>2× typical</c> (brain 0060).</summary>
    /// <param name="request">The outgoing HTTP request message.</param>
    /// <param name="threshold">The duration above which this request is classified as slow; must be greater than zero.</param>
    /// <returns>The same <see cref="HttpRequestMessage"/> instance for fluent chaining.</returns>
    public static HttpRequestMessage SlowAbove(this HttpRequestMessage request, TimeSpan threshold)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (threshold <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(threshold), "Slow threshold must be greater than zero.");
        request.Options.Set(SlowThresholdMsKey, threshold.TotalMilliseconds);
        return request;
    }

    /// <summary>Measures time-to-first-byte (<c>TtfbMs</c>) separately from response body read (<c>ResponseReadMs</c>) for this request.</summary>
    /// <param name="request">The outgoing HTTP request message.</param>
    /// <param name="enabled"><c>true</c> to record separate TTFB and body-read timings; <c>false</c> to disable the split.</param>
    /// <returns>The same <see cref="HttpRequestMessage"/> instance for fluent chaining.</returns>
    public static HttpRequestMessage MeasureTimingSplit(this HttpRequestMessage request, bool enabled = true)
    {
        ArgumentNullException.ThrowIfNull(request);
        request.Options.Set(TimingSplitKey, enabled);
        return request;
    }
}

/// <summary>Ambient override active inside <see cref="ScenarioContext.CallScope"/>.</summary>
internal sealed record CallScopeOverride(string? Name, double? SlowThresholdMs, string? Tag = null);

/// <summary>
/// <see cref="DelegatingHandler"/> that records every <see cref="HttpClient"/> request against the active bee's
/// <see cref="ScenarioContext.Current"/> (brain 0013, 0056, 0060), tagging each call with its step, repetition,
/// normalized endpoint and optional per-call slow threshold. Also marks the request so <see cref="HttpCallDiagnosticTracker"/>
/// does not double-record requests that pass through both this handler and <see cref="SocketsHttpHandler"/>.
/// </summary>
public sealed class RecordingHttpHandler : DelegatingHandler
{
    /// <summary>Initializes a new <see cref="RecordingHttpHandler"/> without an inner handler.</summary>
    public RecordingHttpHandler() { }

    /// <summary>Initializes a new <see cref="RecordingHttpHandler"/> wrapping the specified inner <see cref="HttpMessageHandler"/>.</summary>
    /// <param name="inner">The inner handler to delegate HTTP requests to.</param>
    public RecordingHttpHandler(HttpMessageHandler inner) : base(inner) { }

    /// <inheritdoc/>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var ctx = ScenarioContext.Current;
        if (ctx is null)
            return await base.SendAsync(request, cancellationToken);

        // Idempotent when multiple RecordingHttpHandlers sit in the same pipeline (e.g. a typed client + custom wrapper).
        if (request.Options.TryGetValue(HttpRequestCallExtensions.RecordedKey, out var alreadyRecorded) && alreadyRecorded)
            return await base.SendAsync(request, cancellationToken);

        var offsetMs = ctx.ElapsedMs;
        var step = Math.Max(0, ctx.CurrentStep);
        var rep = ctx.CurrentRep;
        var scope = ctx.CurrentCallScope;
        var measureSplit = ctx.MeasureHttpTimingSplit
            || (request.Options.TryGetValue(HttpRequestCallExtensions.TimingSplitKey, out var reqSplit) && reqSplit);

        request.Options.Set(HttpRequestCallExtensions.RecordedKey, true);
        // The call's span (brain 0063): a child of the current step or actor span. Its traceparent goes on the request here, so it reaches
        // the service whatever handler sits below (also a mock primary handler) and HttpClient does not invent a span of its own.
        var span = ctx.BeginHttpCallSpan(request, makeCurrent: true);
        var prevWireScope = HttpWireTimingTracker.PushScope(out var wireScope, span);
        long startTimestamp = 0;
        var completedNormally = false;
        try
        {
            startTimestamp = Stopwatch.GetTimestamp();
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            double? ttfbMs = null;
            double? responseReadMs = null;
            double durationMs;
            if (measureSplit)
            {
                var ttfbTimestamp = Stopwatch.GetTimestamp();
                await response.Content.LoadIntoBufferAsync(cancellationToken).ConfigureAwait(false);
                var endTimestamp = Stopwatch.GetTimestamp();
                wireScope.TryGetSplitMs(startTimestamp, ttfbTimestamp, endTimestamp, out var ttfb, out var read, out durationMs);
                ttfbMs = ttfb;
                responseReadMs = read;
            }
            else
            {
                var endTimestamp = Stopwatch.GetTimestamp();
                wireScope.TryGetDurationMs(startTimestamp, endTimestamp, out durationMs);
            }

            completedNormally = true;
            var bytes = response.Content.Headers.ContentLength ?? 0;
            var status = (int)response.StatusCode;
            var error = status >= 400 ? $"HTTP {status}" : null;
            ctx.RecordHttpRequest(request, offsetMs, durationMs, status, bytes, error, step, rep, scope, response, ttfbMs, responseReadMs, span);
            return response;
        }
        catch (Exception ex)
        {
            var endTimestamp = Stopwatch.GetTimestamp();
            wireScope.TryGetDurationMs(startTimestamp, endTimestamp, out var durationMs);
            var error = ex is OperationCanceledException && ctx.IsRunStopped ? ExecutionResult.CanceledError : ex.Message;
            ctx.RecordHttpRequest(request, offsetMs, durationMs, null, 0, error, step, rep, scope, span: span);
            throw;
        }
        finally
        {
            HttpWireTimingTracker.PopScope(wireScope, prevWireScope, returnToPool: completedNormally);
            span?.Stop();
            request.Options.Set(HttpRequestCallExtensions.RecordedKey, false);
        }
    }
}

/// <summary>
/// Subscribes once to .NET's <c>HttpHandlerDiagnosticListener</c> so HTTP calls made through user-created <see cref="HttpClient"/>s
/// (e.g. <c>new HttpClient()</c>, <c>new HttpClient(customDelegatingHandler)</c>, third-party SDKs) are automatically measured
/// against <see cref="ScenarioContext.Current"/> without double-counting requests already tracked by <see cref="RecordingHttpHandler"/> (brain 0060).
/// </summary>
internal static class HttpCallDiagnosticTracker
{
    private const string HttpListenerName = "HttpHandlerDiagnosticListener";
    private const string EventRoot = "System.Net.Http.HttpRequestOut";
    private const string EventStart = "System.Net.Http.HttpRequestOut.Start";
    private const string EventStop = "System.Net.Http.HttpRequestOut.Stop";
    private const string EventException = "System.Net.Http.Exception";

    private static readonly HttpRequestOptionsKey<PendingCall> PendingKey = new("Beesharp.DiagPending");
    private static int installed;
    private static int activePending;
    private static IDisposable? allListenersSub;
    private static readonly List<IDisposable> listenerSubs = [];
    private static readonly Lock subLock = new();

    private sealed class PendingCall(ScenarioContext context, double offsetMs, int step, int rep, CallScopeOverride? scope)
    {
        public ScenarioContext Context { get; } = context;
        public double OffsetMs { get; } = offsetMs;
        public long StartTimestamp { get; set; }
        public int Step { get; } = step;
        public int Rep { get; } = rep;
        public CallScopeOverride? Scope { get; } = scope;
        public CallSpan? Span { get; set; }
        public HttpWireTimingTracker.WireTimingScope? WireScope { get; set; }
        public HttpWireTimingTracker.WireTimingScope? PrevWireScope { get; set; }
        public Exception? Exception { get; set; }
        public bool Completed { get; set; }
    }

    private sealed class PayloadAccessors(Type payloadType)
    {
        public PropertyInfo? Request { get; } = payloadType.GetProperty("Request");
        public PropertyInfo? Response { get; } = payloadType.GetProperty("Response");
        public PropertyInfo? Exception { get; } = payloadType.GetProperty("Exception");
        public PropertyInfo? RequestTaskStatus { get; } = payloadType.GetProperty("RequestTaskStatus");
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, PayloadAccessors> AccessorCache = new();

    public static void EnsureInstalled()
    {
        if (Interlocked.Exchange(ref installed, 1) != 0) return;
        allListenersSub = DiagnosticListener.AllListeners.Subscribe(new ListenerRegistrar());
    }

    private sealed class ListenerRegistrar : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name != HttpListenerName) return;
            var observer = new HttpEventObserver();
            var sub = listener.Subscribe(observer, observer.IsEnabled);
            lock (subLock) listenerSubs.Add(sub);
        }

        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }

    private sealed class HttpEventObserver : IObserver<KeyValuePair<string, object?>>
    {
        public bool IsEnabled(string eventName, object? arg1, object? arg2)
        {
            switch (eventName)
            {
                case EventRoot:
                case EventStart:
                    if (ScenarioContext.Current is null) return false;
                    if (arg1 is HttpRequestMessage req && req.Options.TryGetValue(HttpRequestCallExtensions.RecordedKey, out var recorded) && recorded)
                        return false;
                    return true;

                case EventStop:
                case EventException:
                    return ScenarioContext.Current is not null || Volatile.Read(ref activePending) > 0;

                default:
                    return false;
            }
        }

        public void OnNext(KeyValuePair<string, object?> ev)
        {
            if (ev.Value is null) return;

            switch (ev.Key)
            {
                case EventStart:
                    OnStart(ev.Value);
                    break;
                case EventException:
                    OnException(ev.Value);
                    break;
                case EventStop:
                    OnStop(ev.Value);
                    break;
            }
        }

        private static void OnStart(object payload)
        {
            var ctx = ScenarioContext.Current;
            if (ctx is null) return;

            var acc = AccessorCache.GetOrAdd(payload.GetType(), static t => new PayloadAccessors(t));
            if (acc.Request?.GetValue(payload) is not HttpRequestMessage req) return;
            if (req.Options.TryGetValue(HttpRequestCallExtensions.RecordedKey, out var recorded) && recorded) return;
            if (req.Options.TryGetValue(PendingKey, out _)) return;

            var pending = new PendingCall(ctx, ctx.ElapsedMs, Math.Max(0, ctx.CurrentStep), ctx.CurrentRep, ctx.CurrentCallScope);
            // The call's span (brain 0063). HttpClient has just started its own HttpRequestOut activity and injects its span ID after this event;
            // the traceparent set here wins (HttpClient never overwrites one), so the service becomes a child of the call span, not of an unexported intermediate.
            // The span is not made current: the handler below still owns Activity.Current.
            pending.Span = ctx.BeginHttpCallSpan(req, makeCurrent: false);
            pending.PrevWireScope = HttpWireTimingTracker.PushScope(out var wireScope, pending.Span);
            pending.WireScope = wireScope;
            req.Options.Set(PendingKey, pending);
            Interlocked.Increment(ref activePending);
            pending.StartTimestamp = Stopwatch.GetTimestamp();
        }

        private static void OnException(object payload)
        {
            var acc = AccessorCache.GetOrAdd(payload.GetType(), static t => new PayloadAccessors(t));
            if (acc.Request?.GetValue(payload) is not HttpRequestMessage req) return;
            if (!req.Options.TryGetValue(PendingKey, out var pending)) return;
            if (acc.Exception?.GetValue(payload) is Exception ex)
                pending.Exception = ex;
        }

        private static void OnStop(object payload)
        {
            var stopTimestamp = Stopwatch.GetTimestamp();
            var acc = AccessorCache.GetOrAdd(payload.GetType(), static t => new PayloadAccessors(t));
            if (acc.Request?.GetValue(payload) is not HttpRequestMessage req) return;
            if (!req.Options.TryGetValue(PendingKey, out var pending) || pending.Completed) return;

            pending.Completed = true;
            Interlocked.Decrement(ref activePending);

            var durationMs = pending.WireScope is { } wireScope
                ? (wireScope.TryGetDurationMs(pending.StartTimestamp, stopTimestamp, out var wireMs) ? wireMs : wireMs)
                : Stopwatch.GetElapsedTime(pending.StartTimestamp, stopTimestamp).TotalMilliseconds;
            var response = acc.Response?.GetValue(payload) as HttpResponseMessage;

            try
            {
                if (response is not null)
                {
                    var status = (int)response.StatusCode;
                    var bytes = response.Content.Headers.ContentLength ?? 0;
                    var error = status >= 400 ? $"HTTP {status}" : null;
                    pending.Context.RecordHttpRequest(req, pending.OffsetMs, durationMs, status, bytes, error, pending.Step, pending.Rep, pending.Scope, response, span: pending.Span);
                    return;
                }
                RecordFailure(pending, req, durationMs, acc, payload);
            }
            finally
            {
                HttpWireTimingTracker.PopScope(pending.WireScope, pending.PrevWireScope, returnToPool: response is not null);
                pending.Span?.Stop();
            }
        }

        private static void RecordFailure(PendingCall pending, HttpRequestMessage req, double durationMs, PayloadAccessors acc, object payload)
        {

            string err;
            if (pending.Exception is { } ex)
            {
                err = ex is OperationCanceledException && pending.Context.IsRunStopped
                    ? ExecutionResult.CanceledError
                    : ex.Message;
            }
            else if (acc.RequestTaskStatus?.GetValue(payload) is TaskStatus.Canceled)
            {
                err = pending.Context.IsRunStopped ? ExecutionResult.CanceledError : "Request canceled";
            }
            else
            {
                err = "Request failed";
            }

            pending.Context.RecordHttpRequest(req, pending.OffsetMs, durationMs, null, 0, err, pending.Step, pending.Rep, pending.Scope, span: pending.Span);
        }

        public void OnError(Exception error) { }
        public void OnCompleted() { }
    }
}

/// <summary>
/// Listens to .NET's <c>System.Net.Http</c> <see cref="EventSource"/> so HTTP timing is captured at the
/// <c>SocketsHttpHandler</c> wire boundary (<c>RequestContentStop</c>/<c>RequestHeadersStop</c> → <c>ResponseHeadersStop</c> / <c>ResponseContentStop</c> / <c>RequestStop</c>),
/// excluding DNS lookup, TCP/TLS handshake, pool queue wait, client-side request upload, and outer/inner <see cref="DelegatingHandler"/> delays.
/// Falls back to handler timestamps when <c>SocketsHttpHandler</c> is not used.
/// </summary>
internal static class HttpWireTimingTracker
{
    private const string HttpEventSourceName = "System.Net.Http";

    // System.Net.Http.HttpTelemetry EventIds
    private const int EventIdRequestStart = 1;
    private const int EventIdRequestStop = 2;
    private const int EventIdRequestLeftQueue = 6;
    private const int EventIdRequestHeadersStart = 7;
    private const int EventIdRequestHeadersStop = 8;
    private const int EventIdRequestContentStop = 10;
    private const int EventIdResponseHeadersStop = 12;
    private const int EventIdResponseContentStop = 14;

    private const int MaxPoolSize = 512;
    private static readonly AsyncLocal<WireTimingScope?> CurrentScope = new();
    private static readonly System.Collections.Concurrent.ConcurrentQueue<WireTimingScope> ScopePool = new();
    private static int poolCount;
    private static int installed;
    private static HttpEventListener? listener;

    internal sealed class WireTimingScope
    {
        private long requestStartTs;
        private long requestLeftQueueTs;
        internal CallSpan? NetworkSpan;
        private long requestHeadersStartTs;
        private long requestHeadersStopTs;
        private long requestContentStopTs;
        private long responseHeadersStopTs;
        private long responseContentStopTs;
        private long requestStopTs;

        public void Clear() => ResetForAttempt(0);

        public void ResetForAttempt(long ts)
        {
            Volatile.Write(ref requestStartTs, ts);
            Volatile.Write(ref requestLeftQueueTs, 0);
            Volatile.Write(ref requestHeadersStartTs, 0);
            Volatile.Write(ref requestHeadersStopTs, 0);
            Volatile.Write(ref requestContentStopTs, 0);
            Volatile.Write(ref responseHeadersStopTs, 0);
            Volatile.Write(ref responseContentStopTs, 0);
            Volatile.Write(ref requestStopTs, 0);
        }

        public void MarkRequestLeftQueue(long ts) => Volatile.Write(ref requestLeftQueueTs, ts);
        public void MarkRequestHeadersStart(long ts) => Volatile.Write(ref requestHeadersStartTs, ts);
        public void MarkRequestHeadersStop(long ts) => Volatile.Write(ref requestHeadersStopTs, ts);
        public void MarkRequestContentStop(long ts) => Volatile.Write(ref requestContentStopTs, ts);
        public void MarkResponseHeadersStop(long ts) => Volatile.Write(ref responseHeadersStopTs, ts);
        public void MarkResponseContentStop(long ts) => Volatile.Write(ref responseContentStopTs, ts);
        public void MarkRequestStop(long ts) => Volatile.Write(ref requestStopTs, ts);

        private long ResolveStartTimestamp(long endTs)
        {
            var ts = Volatile.Read(ref requestContentStopTs);
            if (ts != 0 && ts <= endTs) return ts;
            ts = Volatile.Read(ref requestHeadersStopTs);
            if (ts != 0 && ts <= endTs) return ts;
            ts = Volatile.Read(ref requestHeadersStartTs);
            if (ts != 0 && ts <= endTs) return ts;
            ts = Volatile.Read(ref requestLeftQueueTs);
            if (ts != 0 && ts <= endTs) return ts;
            return Volatile.Read(ref requestStartTs);
        }

        public bool TryGetDurationMs(long fallbackStartTs, long fallbackEndTs, out double durationMs)
        {
            var headersStop = Volatile.Read(ref responseHeadersStopTs);
            var reqStop = Volatile.Read(ref requestStopTs);
            var endTs = headersStop != 0 ? headersStop
                : reqStop != 0 ? reqStop
                : fallbackEndTs;

            var startTs = ResolveStartTimestamp(endTs);
            if (startTs == 0)
            {
                durationMs = Stopwatch.GetElapsedTime(fallbackStartTs, fallbackEndTs).TotalMilliseconds;
                return false;
            }

            durationMs = endTs >= startTs
                ? Stopwatch.GetElapsedTime(startTs, endTs).TotalMilliseconds
                : Stopwatch.GetElapsedTime(fallbackStartTs, fallbackEndTs).TotalMilliseconds;
            return true;
        }

        public bool TryGetSplitMs(long fallbackStartTs, long fallbackTtfbTs, long fallbackEndTs, out double ttfbMs, out double responseReadMs, out double totalMs)
        {
            var headersStop = Volatile.Read(ref responseHeadersStopTs);
            var reqStop = Volatile.Read(ref requestStopTs);
            var ttfbEndTs = headersStop != 0 ? headersStop
                : reqStop != 0 ? reqStop
                : fallbackTtfbTs;

            var startTs = ResolveStartTimestamp(ttfbEndTs);
            if (startTs == 0)
            {
                ttfbMs = Stopwatch.GetElapsedTime(fallbackStartTs, fallbackTtfbTs).TotalMilliseconds;
                responseReadMs = Stopwatch.GetElapsedTime(fallbackTtfbTs, fallbackEndTs).TotalMilliseconds;
                totalMs = Stopwatch.GetElapsedTime(fallbackStartTs, fallbackEndTs).TotalMilliseconds;
                return false;
            }

            var contentStop = Volatile.Read(ref responseContentStopTs);
            var bodyEndTs = contentStop != 0 ? contentStop : fallbackEndTs;
            if (bodyEndTs < ttfbEndTs) bodyEndTs = ttfbEndTs;

            ttfbMs = ttfbEndTs >= startTs ? Stopwatch.GetElapsedTime(startTs, ttfbEndTs).TotalMilliseconds : 0;
            responseReadMs = Stopwatch.GetElapsedTime(ttfbEndTs, bodyEndTs).TotalMilliseconds;
            totalMs = Stopwatch.GetElapsedTime(startTs, bodyEndTs).TotalMilliseconds;
            return true;
        }
    }

    public static void EnsureInstalled()
    {
        if (Interlocked.Exchange(ref installed, 1) != 0) return;
        listener = new HttpEventListener();
    }

    public static WireTimingScope? PushScope(out WireTimingScope scope, CallSpan? span)
    {
        EnsureInstalled();
        var prev = CurrentScope.Value;
        if (ScopePool.TryDequeue(out var pooled))
        {
            Interlocked.Decrement(ref poolCount);
            pooled.Clear();
            scope = pooled;
        }
        else
        {
            scope = new WireTimingScope();
        }
        if (span is { IsRecorded: true } && BeesharpTracing.NetworkEventsEnabled)
            scope.NetworkSpan = span;
        CurrentScope.Value = scope;
        return prev;
    }

    public static void PopScope(WireTimingScope? scope, WireTimingScope? previous, bool returnToPool)
    {
        CurrentScope.Value = previous;
        if (scope is null) return;
        // A connection attempt may outlive its request and retain this ExecutionContext.
        if (scope.NetworkSpan is not null)
        {
            lock (scope) scope.NetworkSpan = null;
            return;
        }
        if (!returnToPool) return;
        if (Interlocked.Increment(ref poolCount) <= MaxPoolSize)
        {
            scope.Clear();
            ScopePool.Enqueue(scope);
        }
        else
        {
            Interlocked.Decrement(ref poolCount);
        }
    }

    internal static void RecordNetworkEvent(string name)
    {
        if (CurrentScope.Value is not { NetworkSpan: not null } scope) return;
        lock (scope) scope.NetworkSpan?.AddNetworkEvent(name);
    }

    private sealed class HttpEventListener : EventListener
    {
        private EventSource? httpEventSource;

        protected override void OnEventSourceCreated(EventSource eventSource)
        {
            if (eventSource.Name == HttpEventSourceName)
            {
                Volatile.Write(ref httpEventSource, eventSource);
                EnableEvents(eventSource, EventLevel.Informational);
            }
        }

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (!ReferenceEquals(eventData.EventSource, Volatile.Read(ref httpEventSource))) return;
            var scope = CurrentScope.Value;
            if (scope is null) return;

            switch (eventData.EventId)
            {
                case EventIdRequestStart:
                    scope.ResetForAttempt(Stopwatch.GetTimestamp());
                    break;
                case EventIdRequestLeftQueue:
                    scope.MarkRequestLeftQueue(Stopwatch.GetTimestamp());
                    break;
                case EventIdRequestHeadersStart:
                    scope.MarkRequestHeadersStart(Stopwatch.GetTimestamp());
                    break;
                case EventIdRequestHeadersStop:
                    scope.MarkRequestHeadersStop(Stopwatch.GetTimestamp());
                    break;
                case EventIdRequestContentStop:
                    scope.MarkRequestContentStop(Stopwatch.GetTimestamp());
                    break;
                case EventIdResponseHeadersStop:
                    scope.MarkResponseHeadersStop(Stopwatch.GetTimestamp());
                    break;
                case EventIdResponseContentStop:
                    scope.MarkResponseContentStop(Stopwatch.GetTimestamp());
                    break;
                case EventIdRequestStop:
                    scope.MarkRequestStop(Stopwatch.GetTimestamp());
                    break;
            }
        }
    }
}
