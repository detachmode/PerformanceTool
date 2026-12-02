using Beesharp.Services.Tracing;
using Microsoft.Extensions.Configuration;
using OpenTelemetry.Exporter;

namespace Beesharp.Tracing.Tests;

public class TracingSettingsTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();

    [Fact]
    public void Export_is_off_unless_an_endpoint_is_configured()
    {
        var settings = TracingSettings.FromConfiguration(Config());
        Assert.False(settings.Enabled);
        Assert.Null(settings.OtlpEndpoint);
        Assert.Equal("beesharp", settings.ServiceName);
        Assert.False(TracingSettings.Off.Enabled);
    }

    [Fact]
    public void Appsettings_section_enables_export_over_http_protobuf_by_default()
    {
        var settings = TracingSettings.FromConfiguration(Config(("Tracing:OtlpEndpoint", "http://collector:4318")));
        Assert.True(settings.Enabled);
        Assert.Equal(new Uri("http://collector:4318/v1/traces"), settings.OtlpEndpoint);
        Assert.Equal(OtlpExportProtocol.HttpProtobuf, settings.Protocol);
    }

    [Fact]
    public void Grpc_is_used_when_asked_for_and_keeps_the_endpoint_as_written()
    {
        var settings = TracingSettings.FromConfiguration(Config(("Tracing:OtlpEndpoint", "http://collector:4317"), ("Tracing:Protocol", "grpc")));
        Assert.Equal(OtlpExportProtocol.Grpc, settings.Protocol);
        Assert.Equal(new Uri("http://collector:4317"), settings.OtlpEndpoint);
    }

    [Fact]
    public void Standard_otel_environment_variables_are_honoured()
    {
        var settings = TracingSettings.FromConfiguration(Config(
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4317"),
            ("OTEL_EXPORTER_OTLP_PROTOCOL", "grpc"),
            ("OTEL_SERVICE_NAME", "load-lab")));
        Assert.Equal(new Uri("http://collector:4317"), settings.OtlpEndpoint);
        Assert.Equal("load-lab", settings.ServiceName);
    }

    [Fact]
    public void The_tracing_section_wins_over_the_otel_environment_variables()
    {
        var settings = TracingSettings.FromConfiguration(Config(
            ("Tracing:OtlpEndpoint", "http://mine:4318"),
            ("OTEL_EXPORTER_OTLP_ENDPOINT", "http://theirs:4318"),
            ("Tracing:ServiceName", "mine"),
            ("OTEL_SERVICE_NAME", "theirs")));
        Assert.Equal(new Uri("http://mine:4318/v1/traces"), settings.OtlpEndpoint);
        Assert.Equal("mine", settings.ServiceName);
    }

    [Theory]
    [InlineData("http://localhost:4318", "http://localhost:4318/v1/traces")]
    [InlineData("http://localhost:4318/", "http://localhost:4318/v1/traces")]
    [InlineData("http://collector/otlp", "http://collector/otlp/v1/traces")]
    [InlineData("http://localhost:4318/v1/traces", "http://localhost:4318/v1/traces")]
    public void Http_protobuf_gets_the_traces_path_the_dotnet_exporter_needs(string configured, string expected)
    {
        var settings = TracingSettings.FromConfiguration(Config(("Tracing:OtlpEndpoint", configured)));
        Assert.Equal(OtlpExportProtocol.HttpProtobuf, settings.Protocol);
        Assert.Equal(new Uri(expected), settings.OtlpEndpoint);
    }

    [Fact]
    public void A_traces_specific_endpoint_is_used_as_written()
    {
        var settings = TracingSettings.FromConfiguration(Config(
            ("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT", "http://collector:4318/custom/path"),
            ("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf")));
        Assert.Equal(new Uri("http://collector:4318/custom/path"), settings.OtlpEndpoint);
    }

    [Fact]
    public void Sdk_disabled_turns_export_off_even_with_an_endpoint()
    {
        var settings = TracingSettings.FromConfiguration(Config(("OTEL_EXPORTER_OTLP_ENDPOINT", "http://collector:4318"), ("OTEL_SDK_DISABLED", "true")));
        Assert.False(settings.Enabled);
    }

    [Fact]
    public void A_bad_protocol_or_endpoint_fails_naming_the_valid_values()
    {
        var protocol = Assert.Throws<InvalidOperationException>(() => TracingSettings.FromConfiguration(Config(("Tracing:OtlpEndpoint", "http://x:1"), ("Tracing:Protocol", "http/json"))));
        Assert.Contains("http/protobuf (default), grpc", protocol.Message);
        var endpoint = Assert.Throws<InvalidOperationException>(() => TracingSettings.FromConfiguration(Config(("Tracing:OtlpEndpoint", "localhost:4318"))));
        Assert.Contains("http://localhost:4318", endpoint.Message);
    }

    [Fact]
    public void Trace_url_template_is_read_and_trimmed_even_without_otlp_export()
    {
        Assert.Null(TracingSettings.Off.TraceUrlTemplate);
        Assert.Null(TracingSettings.FromConfiguration(Config(("Tracing:TraceUrlTemplate", "   "))).TraceUrlTemplate);

        var offExport = TracingSettings.FromConfiguration(Config(("Tracing:TraceUrlTemplate", "  http://localhost:16686/trace/{traceId}  ")));
        Assert.False(offExport.Enabled);
        Assert.Equal("http://localhost:16686/trace/{traceId}", offExport.TraceUrlTemplate);

        var onExport = TracingSettings.FromConfiguration(Config(
            ("Tracing:OtlpEndpoint", "http://collector:4318"),
            ("Tracing:TraceUrlTemplate", "http://jaeger:16686/trace/{traceId}")));
        Assert.True(onExport.Enabled);
        Assert.Equal("http://jaeger:16686/trace/{traceId}", onExport.TraceUrlTemplate);
    }

    [Fact]
    public void Sampler_defaults_to_parentbased_always_on()
    {
        var settings = TracingSettings.FromConfiguration(Config());
        Assert.Equal(TraceSamplerConfig.Default, settings.EffectiveSampler);
        Assert.Equal(TraceSamplerKind.ParentBasedAlwaysOn, settings.EffectiveSampler.Kind);
        Assert.Equal(1.0, settings.EffectiveSampler.Ratio);
    }

    [Theory]
    [InlineData("always_on", null, TraceSamplerKind.AlwaysOn, 1.0)]
    [InlineData("always_off", null, TraceSamplerKind.AlwaysOff, 0.0)]
    [InlineData("traceidratio", "0.25", TraceSamplerKind.TraceIdRatio, 0.25)]
    [InlineData("traceidratio", null, TraceSamplerKind.TraceIdRatio, 1.0)]
    [InlineData("parentbased_always_on", null, TraceSamplerKind.ParentBasedAlwaysOn, 1.0)]
    [InlineData("parentbased_always_off", null, TraceSamplerKind.ParentBasedAlwaysOff, 0.0)]
    [InlineData("parentbased_traceidratio", "0.1", TraceSamplerKind.ParentBasedTraceIdRatio, 0.1)]
    [InlineData("parentbased_traceidratio", "0", TraceSamplerKind.ParentBasedTraceIdRatio, 0.0)]
    [InlineData("parentbased_traceidratio", "1", TraceSamplerKind.ParentBasedTraceIdRatio, 1.0)]
    [InlineData(null, "0.2", TraceSamplerKind.ParentBasedTraceIdRatio, 0.2)]
    public void Standard_otel_sampler_environment_variables_are_honoured(string? sampler, string? arg, TraceSamplerKind expectedKind, double expectedRatio)
    {
        var entries = new List<(string, string)>();
        if (sampler is not null) entries.Add(("OTEL_TRACES_SAMPLER", sampler));
        if (arg is not null) entries.Add(("OTEL_TRACES_SAMPLER_ARG", arg));

        var settings = TracingSettings.FromConfiguration(Config([.. entries]));
        Assert.Equal(expectedKind, settings.EffectiveSampler.Kind);
        Assert.Equal(expectedRatio, settings.EffectiveSampler.Ratio);
    }

    [Fact]
    public void Tracing_section_sampler_wins_over_otel_environment_variables()
    {
        var settings = TracingSettings.FromConfiguration(Config(
            ("Tracing:Sampler", "traceidratio"),
            ("Tracing:SamplerArg", "0.15"),
            ("OTEL_TRACES_SAMPLER", "always_off"),
            ("OTEL_TRACES_SAMPLER_ARG", "0.9")));
        Assert.Equal(TraceSamplerKind.TraceIdRatio, settings.EffectiveSampler.Kind);
        Assert.Equal(0.15, settings.EffectiveSampler.Ratio);
    }

    [Fact]
    public void A_bad_sampler_or_ratio_fails_naming_the_valid_values()
    {
        var badSampler = Assert.Throws<InvalidOperationException>(() =>
            TracingSettings.FromConfiguration(Config(("OTEL_TRACES_SAMPLER", "random"))));
        Assert.Contains("parentbased_traceidratio", badSampler.Message);

        foreach (var badArg in new[] { "-0.1", "1.5", "abc", "NaN" })
        {
            var ex = Assert.Throws<InvalidOperationException>(() =>
                TracingSettings.FromConfiguration(Config(("OTEL_TRACES_SAMPLER", "traceidratio"), ("OTEL_TRACES_SAMPLER_ARG", badArg))));
            Assert.Contains("0.0 and 1.0", ex.Message);
        }
    }
}
