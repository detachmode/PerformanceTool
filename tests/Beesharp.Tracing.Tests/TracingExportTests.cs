using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Diagnostics;
using System.Net;
using Beesharp.Services;
using Beesharp.Services.Scenarios;
using Beesharp.Services.Tracing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Trace;

namespace Beesharp.Tracing.Tests;

/// <summary>What leaves Beesharp (brain 0063): actor, step and call spans, only when export is configured, and never a reason for a run to fail or wait.</summary>
public class TracingExportTests
{
    public sealed record Params;
    public sealed record SignIn;
    public sealed record Pay;
    public union TwoSteps(SignIn, Pay);

    private sealed class TwoStepScenario : Scenario<Params, TwoSteps>
    {
        public override string Id => "two-steps";
        public override string Name => "Two steps";
        public override string Description => "Test";
        protected override TwoSteps StartStep(Params p) => new SignIn();

        protected override async Task<TwoSteps?> RunStepAsync(TwoSteps step, Params p, ScenarioContext ctx, CancellationToken ct)
        {
            switch (step)
            {
                case SignIn:
                    await ctx.Http.GetAsync("http://shop.test/login", ct);
                    return new Pay();
                default:
                    await ctx.Http.PostAsync("http://shop.test/pay", new StringContent("{}"), ct);
                    return null;
            }
        }
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public List<string?> Traceparents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Traceparents)
                Traceparents.Add(request.Headers.TryGetValues("traceparent", out var v) ? v.Single() : null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    private static async Task<(string TraceId, bool IsRecorded, IReadOnlyList<RecordedCall> Calls, IReadOnlyList<string?> Traceparents)> PlayActorDetailedAsync()
    {
        var scenario = new TwoStepScenario();
        var stub = new StubHandler();
        var calls = new List<RecordedCall>();
        using var trace = ActorTrace.Start(new ActorTraceInfo("Checkout", "run-1", scenario.Id, 1, 1, scenario.Steps))!;
        using var http = new HttpClient(new RecordingHttpHandler(stub));
        var ctx = new ScenarioContext(http, callSink: calls.Add, trace: trace);
        using (ctx.Activate())
            await ((IScenario)scenario).ExecuteAsync(new Params(), ctx, CancellationToken.None);
        trace.Complete(true, null, false);
        return (trace.TraceId, trace.IsRecorded, calls, stub.Traceparents);
    }

    private static async Task<string> PlayActorAsync() => (await PlayActorDetailedAsync()).TraceId;

    [Theory]
    [InlineData(null, true)]
    [InlineData("true", true)]
    [InlineData("false", false)]
    public async Task Network_events_follow_the_call_that_opens_the_connection(string? setting, bool enabled)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        async Task ServeAsync()
        {
            using var socket = await listener.AcceptTcpClientAsync(ct);
            using var tls = new SslStream(socket.GetStream());
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, ct);
            using var reader = new StreamReader(tls);
            for (var i = 0; i < 2; i++)
            {
                while (await reader.ReadLineAsync(ct) is { Length: > 0 }) { }
                await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"), ct);
            }
        }

        var server = ServeAsync();
        var exported = new List<Activity>();
        var settings = TracingSettings.FromConfiguration(setting is null ? Config() : Config(("Tracing:NetworkEvents", setting)));
        using var provider = TracingRegistration.BuildBeesharpTracerProvider(settings, b => b.AddInMemoryExporter(exported));
        using var trace = ActorTrace.Start(new ActorTraceInfo("Checkout", "run-1", "test", 1, 1, new TwoStepScenario().Steps))!;
        using var http = new HttpClient(new RecordingHttpHandler(new SocketsHttpHandler
        {
            UseProxy = false,
            SslOptions = new() { RemoteCertificateValidationCallback = (_, cert, _, _) => certificate.Equals(cert) }
        }));
        var calls = new List<RecordedCall>();
        var ctx = new ScenarioContext(http, callSink: calls.Add, trace: trace);
        using (ctx.Activate())
        {
            for (var i = 0; i < 2; i++)
            {
                using var response = await http.GetAsync($"https://{listener.LocalEndpoint}/{i}", ct);
                response.EnsureSuccessStatusCode();
            }
        }
        await server;
        Assert.Equal(2, calls.Count);
        string[] Events(int i) => exported.Single(a => a.SpanId.ToHexString() == calls[i].SpanId).Events.Select(e => e.Name).ToArray();
        if (!enabled)
        {
            Assert.Empty(Events(0));
            Assert.Empty(Events(1));
            return;
        }
        foreach (var name in new[] { "ConnectStart", "ConnectStop", "HandshakeStart", "HandshakeStop", "ConnectionEstablished" })
        {
            Assert.Contains(name, Events(0));
            Assert.DoesNotContain(name, Events(1));
        }
        Assert.Contains("RequestHeadersStart", Events(1));
        Assert.Contains("ResponseHeadersStop", Events(1));
    }

    [Fact]
    public void Export_is_off_by_default_nothing_is_registered()
    {
        var services = new ServiceCollection().AddBeesharpTracing(Config());
        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<TracingSettings>().Enabled);
        Assert.Null(provider.GetService<TracerProvider>());
        Assert.Null(TracingRegistration.BuildBeesharpTracerProvider(TracingSettings.Off));
    }

    [Fact]
    public async Task Calls_still_get_a_trace_id_when_no_exporter_is_configured()
    {
        // No tracer provider at all: the always-on listener inside Beesharp keeps the trace context.
        var traceId = await PlayActorAsync();
        Assert.Matches("^[0-9a-f]{32}$", traceId);
    }

    [Fact]
    public async Task Each_request_propagates_its_own_parent_span_in_the_same_bee_trace()
    {
        var result = await PlayActorDetailedAsync();
        Assert.Equal(2, result.Calls.Count);
        Assert.Equal(2, result.Traceparents.Count);
        Assert.NotEqual(result.Calls[0].SpanId, result.Calls[1].SpanId);
        for (var i = 0; i < result.Calls.Count; i++)
        {
            var call = result.Calls[i];
            Assert.Equal(result.TraceId, call.TraceId);
            Assert.StartsWith($"00-{result.TraceId}-{call.SpanId}-", result.Traceparents[i], StringComparison.Ordinal);
            Assert.True(IsSampledTraceparent(result.Traceparents[i]));
        }
    }

    [Fact]
    public async Task With_an_exporter_the_actor_step_and_call_spans_are_exported_and_nothing_else()
    {
        var exported = new List<Activity>();
        var services = new ServiceCollection().AddBeesharpTracing(Config(), b => b.AddInMemoryExporter(exported));
        using var provider = services.BuildServiceProvider();
        using var tracer = provider.GetRequiredService<TracerProvider>();

        // Traffic that is not an actor's: another source, and an HttpClient request outside any actor (Beesharp's own UI/API/assistant traffic looks like this).
        using (var other = new ActivitySource("Microsoft.AspNetCore"))
        using (other.StartActivity("GET /api/runs/current"))
            await new HttpClient(new StubHandler()).GetAsync("http://assistant.test/v1/chat");

        var traceId = await PlayActorAsync();
        tracer.ForceFlush();

        Activity[] spans;
        lock (exported) spans = exported.ToArray();
        Assert.All(spans, s => Assert.Equal(BeesharpTracing.SourceName, s.Source.Name));
        Assert.All(spans, s => Assert.Equal(traceId, s.TraceId.ToHexString()));
        Assert.Equal(5, spans.Length); // actor, 2 steps, 2 calls
        var actor = Assert.Single(spans, s => s.ParentSpanId == default);
        Assert.Equal("Checkout", actor.DisplayName);
        var steps = spans.Where(s => s.ParentSpanId == actor.SpanId).ToArray();
        Assert.Equal(2, steps.Length);
        Assert.Equal(2, spans.Count(s => steps.Any(st => st.SpanId == s.ParentSpanId)));
        Assert.All(spans, s => Assert.True((s.ActivityTraceFlags & ActivityTraceFlags.Recorded) != 0));
    }

    [Fact]
    public async Task A_collector_that_is_down_never_fails_or_slows_the_actor()
    {
        var config = Config(("Tracing:OtlpEndpoint", "http://127.0.0.1:9"));
        var services = new ServiceCollection().AddBeesharpTracing(config);
        using var provider = services.BuildServiceProvider();
        var tracer = provider.GetRequiredService<TracerProvider>();

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) await PlayActorAsync();
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"20 actors took {watch.Elapsed}: the exporter must not be in their way");

        // Shutting down gives up on the dead collector after its 3 second timeout instead of hanging.
        var shutdown = Stopwatch.StartNew();
        tracer.Dispose();
        Assert.True(shutdown.Elapsed < TimeSpan.FromSeconds(30), $"shutdown took {shutdown.Elapsed}");
    }

    [Fact]
    public void Without_a_host_the_same_provider_can_be_built_for_the_command_line_tool()
    {
        var exported = new List<Activity>();
        using var tracer = TracingRegistration.BuildBeesharpTracerProvider(TracingSettings.Off, b => b.AddInMemoryExporter(exported));
        Assert.NotNull(tracer);
    }

    private static bool IsSampledTraceparent(string? header)
    {
        Assert.NotNull(header);
        var parts = header.Split('-');
        Assert.Equal(4, parts.Length);
        return (Convert.ToInt32(parts[3], 16) & 1) == 1;
    }

    [Fact]
    public async Task Always_off_sampler_exports_nothing_and_propagates_unsampled_traceparent()
    {
        var exported = new List<Activity>();
        var config = Config(("OTEL_TRACES_SAMPLER", "always_off"));
        var services = new ServiceCollection().AddBeesharpTracing(config, b => b.AddInMemoryExporter(exported));
        using var provider = services.BuildServiceProvider();
        using var tracer = provider.GetRequiredService<TracerProvider>();

        var result = await PlayActorDetailedAsync();
        tracer.ForceFlush();

        Assert.False(result.IsRecorded);
        Assert.Empty(exported);
        Assert.Equal(2, result.Traceparents.Count);
        Assert.All(result.Traceparents, tp =>
        {
            Assert.False(IsSampledTraceparent(tp));
            Assert.Contains(result.TraceId, tp!, StringComparison.Ordinal);
        });
        Assert.All(result.Calls, c =>
        {
            Assert.Null(c.TraceId);
            Assert.Null(c.SpanId);
        });
    }

    [Fact]
    public async Task Ratio_sampler_exports_only_sampled_actors_and_propagates_matching_flags()
    {
        var exported = new List<Activity>();
        var config = Config(("OTEL_TRACES_SAMPLER_ARG", "0.3"));
        var services = new ServiceCollection().AddBeesharpTracing(config, b => b.AddInMemoryExporter(exported));
        using var provider = services.BuildServiceProvider();
        using var tracer = provider.GetRequiredService<TracerProvider>();

        var recordedIds = new HashSet<string>();
        var droppedIds = new HashSet<string>();
        for (var i = 0; i < 40; i++)
        {
            var result = await PlayActorDetailedAsync();
            if (result.IsRecorded)
            {
                recordedIds.Add(result.TraceId);
                Assert.All(result.Traceparents, tp => Assert.True(IsSampledTraceparent(tp)));
                Assert.All(result.Calls, c => Assert.Equal(result.TraceId, c.TraceId));
            }
            else
            {
                droppedIds.Add(result.TraceId);
                Assert.All(result.Traceparents, tp => Assert.False(IsSampledTraceparent(tp)));
                Assert.All(result.Calls, c => Assert.Null(c.TraceId));
            }
        }

        tracer.ForceFlush();
        Assert.NotEmpty(recordedIds);
        Assert.NotEmpty(droppedIds);

        Activity[] spans;
        lock (exported) spans = exported.ToArray();
        Assert.Equal(recordedIds.Count * 5, spans.Length);
        Assert.Equal(recordedIds, spans.Select(s => s.TraceId.ToHexString()).ToHashSet());
    }

    [Fact]
    public async Task Fallback_sampler_works_without_an_otel_exporter_and_restores_on_dispose()
    {
        var settings = TracingSettings.FromConfiguration(Config(("OTEL_TRACES_SAMPLER", "always_off")));
        Assert.False(settings.Enabled);

        using (TracingRegistration.ApplyFallbackSampler(settings))
        {
            var dropped = await PlayActorDetailedAsync();
            Assert.False(dropped.IsRecorded);
            Assert.All(dropped.Traceparents, tp => Assert.False(IsSampledTraceparent(tp)));
            Assert.All(dropped.Calls, c => Assert.Null(c.TraceId));
        }

        var restored = await PlayActorDetailedAsync();
        Assert.True(restored.IsRecorded);
        Assert.All(restored.Traceparents, tp => Assert.True(IsSampledTraceparent(tp)));
        Assert.All(restored.Calls, c => Assert.Equal(restored.TraceId, c.TraceId));
    }
}
