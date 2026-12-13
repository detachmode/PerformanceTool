using System.Diagnostics.Tracing;
using Beesharp.Services.Scenarios;
using System.Buffers.Binary;
using System.Diagnostics;

namespace Beesharp.Services.Tracing;

/// <summary>Standard OpenTelemetry trace sampler kinds (matching <c>OTEL_TRACES_SAMPLER</c>).</summary>
public enum TraceSamplerKind
{
    /// <summary>Sample every trace (<c>always_on</c>).</summary>
    AlwaysOn,

    /// <summary>Drop every trace (<c>always_off</c>); still propagates <c>traceparent</c> with flag <c>-00</c>.</summary>
    AlwaysOff,

    /// <summary>Deterministically sample a fraction of traces by trace ID (<c>traceidratio</c>).</summary>
    TraceIdRatio,

    /// <summary>Follow the parent span's sampled flag; sample root traces (<c>parentbased_always_on</c>).</summary>
    ParentBasedAlwaysOn,

    /// <summary>Follow the parent span's sampled flag; drop root traces (<c>parentbased_always_off</c>).</summary>
    ParentBasedAlwaysOff,

    /// <summary>Follow the parent span's sampled flag; sample root traces by trace ID ratio (<c>parentbased_traceidratio</c>).</summary>
    ParentBasedTraceIdRatio,
}

/// <summary>Trace sampling policy shared by <see cref="BeesharpTracing"/> and the OpenTelemetry SDK registration.</summary>
/// <param name="Kind">The sampling strategy.</param>
/// <param name="Ratio">Sampling ratio in <c>[0.0, 1.0]</c> for ratio-based samplers; ignored otherwise.</param>
public sealed record TraceSamplerConfig(TraceSamplerKind Kind, double Ratio = 1.0)
{
    /// <summary>Default policy: sample 100% of root traces and respect parent decisions (<c>parentbased_always_on</c>).</summary>
    public static TraceSamplerConfig Default { get; } = new(TraceSamplerKind.ParentBasedAlwaysOn, 1.0);
}

/// <summary>
/// Beesharp's own <see cref="ActivitySource"/> (brain 0063). Every actor (bee) is the root of one distributed trace; steps and calls are its children.
/// Core depends only on <c>System.Diagnostics</c>: an OpenTelemetry SDK in the host (<c>AddSource(<see cref="SourceName"/>)</c>) turns these spans into exports.
/// </summary>
/// <remarks>
/// A <see cref="ActivitySource"/> returns <see langword="null"/> from <c>StartActivity</c> while nobody listens, which would leave calls without a trace ID
/// whenever no exporter is configured. So the first use installs one <see cref="ActivityListener"/> for this source (brain 0063). When an external OpenTelemetry
/// <c>TracerProvider</c> is registered via <see cref="UseExternalSampler"/>, this fallback listener returns <see cref="ActivitySamplingResult.PropagationData"/> so the
/// OTel SDK's sampler controls whether each trace is recorded (<c>-01</c>) or dropped (<c>-00</c>) while unsampled bees still propagate a valid W3C <c>traceparent</c>.
/// When no external sampler is active, the fallback listener evaluates the configured <see cref="TraceSamplerConfig"/> (defaulting to always-on).
/// </remarks>
public static class BeesharpTracing
{
    /// <summary>Name of the <see cref="ActivitySource"/> that carries all actor, step and call spans. Add it to a <c>TracerProvider</c> to export them.</summary>
    public const string SourceName = "Beesharp";

    private static int externalSamplerCount;
    private static TraceSamplerConfig fallbackSampler = TraceSamplerConfig.Default;

    private static readonly ActivityListener Listener = new()
    {
        ShouldListenTo = static source => source.Name == SourceName,
        Sample = Sample,
        SampleUsingParentId = SampleUsingParentId,
    };

    /// <summary>The <see cref="ActivitySource"/> of all Beesharp spans. Touching it installs the fallback listener.</summary>
    public static ActivitySource Source { get; } = Create();

    /// <summary>
    /// Marks that an external sampler (such as an OpenTelemetry <c>TracerProvider</c>) is listening to <see cref="Source"/>.
    /// While active, Beesharp's fallback listener returns <see cref="ActivitySamplingResult.PropagationData"/> so the external sampler
    /// can drop traces (<c>-00</c>) or promote them to <see cref="ActivitySamplingResult.AllDataAndRecorded"/> (<c>-01</c>).
    /// Dispose the returned handle when the external provider is disposed.
    /// </summary>
    /// <returns>A handle whose disposal releases this external-sampler registration.</returns>
    public static IDisposable UseExternalSampler()
    {
        Interlocked.Increment(ref externalSamplerCount);
        return new CallbackScope(static () => Interlocked.Decrement(ref externalSamplerCount));
    }

    /// <summary>
    /// Sets the fallback sampling policy used by Beesharp's built-in listener when no external sampler is active
    /// (for example when OTLP export is off, yet <c>OTEL_TRACES_SAMPLER</c> / <c>OTEL_TRACES_SAMPLER_ARG</c> is configured).
    /// Dispose the returned handle to restore the previous fallback policy.
    /// </summary>
    /// <param name="sampler">The fallback sampling policy to apply.</param>
    /// <returns>A handle whose disposal restores the previous fallback policy.</returns>
    public static IDisposable UseFallbackSampler(TraceSamplerConfig sampler)
    {
        ArgumentNullException.ThrowIfNull(sampler);
        var previous = Interlocked.Exchange(ref fallbackSampler, sampler);
        return new CallbackScope(() => Interlocked.Exchange(ref fallbackSampler, previous));
    }

    private static ActivitySource Create()
    {
        ActivitySource.AddActivityListener(Listener);
        return new ActivitySource(SourceName, typeof(BeesharpTracing).Assembly.GetName().Version?.ToString());
    }

    private static ActivitySamplingResult Sample(ref ActivityCreationOptions<ActivityContext> options)
    {
        if (Volatile.Read(ref externalSamplerCount) > 0)
            return ActivitySamplingResult.PropagationData;

        return Evaluate(Volatile.Read(ref fallbackSampler), options.TraceId, options.Parent);
    }

    private static ActivitySamplingResult SampleUsingParentId(ref ActivityCreationOptions<string> options)
    {
        if (Volatile.Read(ref externalSamplerCount) > 0)
            return ActivitySamplingResult.PropagationData;

        return Evaluate(Volatile.Read(ref fallbackSampler), options.TraceId, default);
    }

    private static ActivitySamplingResult Evaluate(TraceSamplerConfig config, ActivityTraceId traceId, ActivityContext parent) => config.Kind switch
    {
        TraceSamplerKind.AlwaysOn => ActivitySamplingResult.AllDataAndRecorded,
        TraceSamplerKind.AlwaysOff => ActivitySamplingResult.PropagationData,
        TraceSamplerKind.TraceIdRatio => SampleByTraceId(traceId, config.Ratio),
        TraceSamplerKind.ParentBasedAlwaysOn => parent.TraceId != default
            ? (parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded) ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.PropagationData)
            : ActivitySamplingResult.AllDataAndRecorded,
        TraceSamplerKind.ParentBasedAlwaysOff => parent.TraceId != default
            ? (parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded) ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.PropagationData)
            : ActivitySamplingResult.PropagationData,
        TraceSamplerKind.ParentBasedTraceIdRatio => parent.TraceId != default
            ? (parent.TraceFlags.HasFlag(ActivityTraceFlags.Recorded) ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.PropagationData)
            : SampleByTraceId(traceId, config.Ratio),
        _ => ActivitySamplingResult.AllDataAndRecorded,
    };

    private static ActivitySamplingResult SampleByTraceId(ActivityTraceId traceId, double ratio)
    {
        if (ratio <= 0.0) return ActivitySamplingResult.PropagationData;
        if (ratio >= 1.0) return ActivitySamplingResult.AllDataAndRecorded;

        Span<byte> bytes = stackalloc byte[16];
        traceId.CopyTo(bytes);
        var value = BinaryPrimitives.ReadUInt64BigEndian(bytes[8..]);
        var threshold = (ulong)(ratio * ulong.MaxValue);
        return value < threshold ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.PropagationData;
    }

    private static readonly object NetworkLock = new();
    private static NetworkListener? networkListener;
    private static int networkUsers;
    internal static bool NetworkEventsEnabled => Volatile.Read(ref networkUsers) > 0;

    /// <summary>Collect network milestones on sampled HTTP calls until the returned handle is disposed.</summary>
    public static IDisposable EnableNetworkEvents()
    {
        lock (NetworkLock)
        {
            networkListener ??= new NetworkListener();
            networkUsers++;
        }
        return new CallbackScope(static () =>
        {
            lock (NetworkLock)
            {
                if (--networkUsers != 0) return;
                networkListener?.Dispose();
                networkListener = null;
            }
        });
    }

    private sealed class NetworkListener : EventListener
    {
        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets" or "System.Net.Security")
                EnableEvents(source, EventLevel.Informational);
        }

        protected override void OnEventWritten(EventWrittenEventArgs data)
        {
            // Only names and timestamps. Payloads may contain hosts, paths and other private data.
            switch (data.EventName)
            {
                case "ResolutionStart" or "ResolutionStop" or "ResolutionFailed":
                case "ConnectStart" or "ConnectStop" or "ConnectFailed":
                case "HandshakeStart" or "HandshakeStop" or "HandshakeFailed":
                case "ConnectionEstablished" or "RequestLeftQueue":
                case "RequestHeadersStart" or "RequestHeadersStop" or "RequestContentStop":
                case "ResponseHeadersStart" or "ResponseHeadersStop" or "ResponseContentStop":
                    HttpWireTimingTracker.RecordNetworkEvent(data.EventName);
                    break;
            }
        }
    }

    private sealed class CallbackScope(Action onDispose) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
                onDispose();
        }
    }
}
