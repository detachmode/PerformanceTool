# 0079. Configurable trace sampling and selective trace fetching

- Status: Accepted
- Date: 2026-12-02

## What
- **`BeesharpTracing` (`src/Beesharp.Core/Services/Tracing/BeesharpTracing.cs`)** no longer forces `ActivitySamplingResult.AllDataAndRecorded` unconditionally:
  - When an external OpenTelemetry `TracerProvider` is active (`UseExternalSampler()`), the built-in fallback listener returns `ActivitySamplingResult.PropagationData`. In .NET `System.Diagnostics`, `ActivitySource` takes the maximum `ActivitySamplingResult` across listeners, so the OTel SDK's sampler now controls whether each actor is recorded (`AllDataAndRecorded`, `traceparent` sampled bit `1`) or dropped (`PropagationData`, `traceparent` sampled bit `0`).
  - When no external `TracerProvider` is active (OTLP export off), the fallback listener evaluates `TraceSamplerConfig` (default `parentbased_always_on`, so plain Beesharp stays 100% sampled). `UseFallbackSampler(...)` applies a configured sampler even without an OTLP exporter.
- **`TracingSettings` & `TracingRegistration` (`src/Beesharp.Tracing`)** read `Tracing:Sampler` / `Tracing:SamplerArg` and the standard `OTEL_TRACES_SAMPLER` / `OTEL_TRACES_SAMPLER_ARG` (`Tracing:*` wins over `OTEL_*`). Supported samplers: `always_on`, `always_off`, `traceidratio`, `parentbased_always_on` (default), `parentbased_always_off`, `parentbased_traceidratio`. Setting only `OTEL_TRACES_SAMPLER_ARG` / `Tracing:SamplerArg` (e.g. `0.1`) defaults the sampler to `parentbased_traceidratio`. `TracingRegistration` configures the OTel `TracerProvider` with that sampler (instead of hardcoded `AlwaysOnSampler`) and registers an `ExternalSamplerScopeProcessor` to toggle `UseExternalSampler()` for the provider's lifetime. `BeesharpApp` and `CliApp` also apply `ApplyFallbackSampler(settings)` so sampling works even when OTLP export is disabled.
- **`ActorTrace` (`src/Beesharp.Core/Services/Tracing/ActorTrace.cs`), `IScenario.cs`, `LoadRunner.cs`**:
  - `ActorTrace.IsRecorded` (and `CallSpan.IsRecorded`) expose `activity.Recorded`.
  - Outgoing HTTP calls always propagate `traceparent` (with sampled bit `0` for dropped bees so downstream `parentbased_*` services drop them too); tag/status writes are skipped when `!activity.IsAllDataRequested`.
  - Unsampled bees and calls record `TraceId = null` (and `SpanId = null`) on `ExecutionResult` and `RecordedCall`. Because `TraceSelector.Observe` skips bees with a null/empty `TraceId`, background trace fetching only queries Jaeger/trace stores for sampled bees (100% hit rate at any sampling ratio) and the UI/CLI do not show dead trace links.

## Why
Under high load, forcing 100% trace recording in `BeesharpTracing` and `TracingRegistration` overrode `OTEL_TRACES_SAMPLER` / `OTEL_TRACES_SAMPLER_ARG`, forcing downstream services (`parentbased_traceidratio`) and Jaeger to ingest 100% of load-test traffic. Meanwhile, passing unsampled trace IDs into `TraceSelector` caused post-run trace fetching to query Jaeger for traces that had been dropped. Letting Beesharp control sampling from a single `OTEL_TRACES_SAMPLER_ARG` / `OTEL_TRACES_SAMPLER` setting reduces cluster OTel CPU and storage proportionally while keeping post-run trace fetching accurate.

## Consequences
- With no sampler configured, behaviour is unchanged (100% sampled, `-01`/`-03` on the wire).
- Unsampled bees have `TraceId == null` in storage, UI, and CLI (`runs trace` reports `no-trace-id`), while their HTTP requests still carry a valid W3C `traceparent` with the sampled bit cleared so downstream services drop them consistently.
- `TraceAnalytics.BuildHotspots` continues to count all calls for endpoint totals/slow counts while profiling only the fetched (sampled) traces.
