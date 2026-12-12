using Beesharp.Services.Runtime;
using Beesharp.Services;
using Beesharp.Client.Data;

namespace Beesharp.Client.Runs;

// What the pages read from an IRunSource. Everything is bounded (brain 0021): counters are kept incrementally, bee records are tiny,
// and the heavy detail (calls, log lines) is only held for the most recent bees of each scenario.

public enum FakeRunState { Idle, Running, Paused, Finished }

/// <summary>
/// Mutually exclusive workspace view context carried by every <see cref="RunSnapshot"/>:
/// <see cref="IdlePlan"/> (editing/configuring the draft plan, no run data),
/// <see cref="LiveRun"/> (active run in progress, read-only plan snapshot),
/// <see cref="FinishedRun"/> (completed live run; editing detaches cleanly to <see cref="IdlePlan"/>),
/// <see cref="HistoricalRun"/> (stored run from History; read-only, leaves draft plan untouched).
/// </summary>
public enum RunViewMode { IdlePlan, LiveRun, FinishedRun, HistoricalRun }

/// <summary>How a bee ended. Drives the only colours of the run views: failed = red, slow = amber (brain 0018).</summary>
public enum BeeOutcome : byte { Ok = 0, Slow = 1, Failed = 2 }

/// <summary>
/// One call inside a bee's playthrough (docs/context.md). Times are relative to the start of the bee. A skipped call never ran
/// because an earlier call of the bee failed. <see cref="TypicalMs"/> is what <see cref="SlowCallRule"/> compared against.
/// The error text is kept once in the run's <see cref="ErrorDictionary"/> (brain 0028); <see cref="Error"/> resolves it.
/// <see cref="Rep"/> is which repetition of the step the call belongs to (0 based; 0 for a step that runs once).
/// <see cref="Step"/> is the index of the scenario step the call belongs to (brain 0056); 0 for a scenario without steps.
/// </summary>
public sealed record FakeCall(
    int Index,
    string Name,
    double OffsetMs,
    double DurationMs,
    int? Status,
    int ErrorId,
    bool Skipped,
    double ThinkBeforeMs,
    bool Slow = false,
    double? TypicalMs = null,
    ErrorDictionary? Errors = null,
    int Step = 0,
    int Rep = 0,
    string? Endpoint = null,
    double? SlowThresholdMs = null,
    string? RawUrl = null,
    string? TraceId = null,
    string? SpanId = null)
{
    public string? Error => Errors?.Resolve(ErrorId);
    public bool Failed => !Skipped && ErrorId != ErrorDictionary.None;
}

/// <summary>
/// One log statement of one bee (brain 0012): level, message, optional exception and the bee's scope values.
/// Exception texts (and repeated messages) can be stored in the run's <see cref="ErrorDictionary"/> (brain 0028); <see cref="Message"/> and
/// <see cref="Exception"/> resolve them, so readers do not care.
/// </summary>
public sealed class FakeLogEntry
{
    public static readonly string[] Levels = ["Trace", "Debug", "Information", "Warning", "Error"];
    public static int Rank(string level) => Array.IndexOf(Levels, level);

    private readonly string? message, exception;
    private readonly int messageId, exceptionId;
    private readonly ErrorDictionary? errors;

    public FakeLogEntry(double atSeconds, DateTimeOffset timestamp, string level, string message, string? exception, int entry, int sequence,
        IReadOnlyDictionary<string, string> scope, int? callIndex = null, int step = 0, int rep = 0)
    {
        AtSeconds = atSeconds; Timestamp = timestamp; Level = level; this.message = message; this.exception = exception;
        Entry = entry; Sequence = sequence; Scope = scope; CallIndex = callIndex; Step = step; Rep = rep;
        LevelRank = Rank(level);
    }

    /// <summary>A log entry whose message and exception texts are interned in <paramref name="errors"/> (ids from <see cref="ErrorDictionary.Intern"/>).</summary>
    public FakeLogEntry(double atSeconds, DateTimeOffset timestamp, string level, int messageId, int exceptionId, ErrorDictionary errors, int entry, int sequence,
        IReadOnlyDictionary<string, string> scope, int? callIndex = null, int step = 0, int rep = 0)
        : this(atSeconds, timestamp, level, null!, null, entry, sequence, scope, callIndex, step, rep)
    {
        message = null; this.messageId = messageId; this.exceptionId = exceptionId; this.errors = errors;
    }

    /// <summary>A log entry with its own message text (unique, not worth interning) and an interned exception text.</summary>
    public FakeLogEntry(double atSeconds, DateTimeOffset timestamp, string level, string message, int exceptionId, ErrorDictionary errors, int entry, int sequence,
        IReadOnlyDictionary<string, string> scope, int? callIndex = null, int step = 0, int rep = 0)
        : this(atSeconds, timestamp, level, message, null, entry, sequence, scope, callIndex, step, rep)
    {
        this.exceptionId = exceptionId; this.errors = errors;
    }

    public double AtSeconds { get; }
    public DateTimeOffset Timestamp { get; }
    public string Level { get; }
    public string Message => message ?? errors?.Resolve(messageId) ?? "";
    public string? Exception => exception ?? errors?.Resolve(exceptionId);
    public int Entry { get; }
    public int Sequence { get; }
    public IReadOnlyDictionary<string, string> Scope { get; }
    public int? CallIndex { get; }
    public int Step { get; }
    public int Rep { get; }
    public int LevelRank { get; }
}

/// <summary>
/// The small, permanent record of one finished bee. Cheap enough to keep for hours of run. The error text lives once in the
/// run's <see cref="ErrorDictionary"/> (brain 0028); <see cref="Error"/> resolves it.
/// </summary>
public readonly record struct BeeRecord(int Sequence, int Entry, double StartedAt, double DurationMs, int SlowCalls, int ErrorId, ErrorDictionary? Errors, byte RatioCode = 0, int FailedStep = -1, int FailedRep = -1)
{
    /// <summary>The scenario step the bee failed at (brain 0056), -1 when it did not fail or its scenario has no steps.</summary>
    public string? Error => Errors?.Resolve(ErrorId);
    public bool Failed => ErrorId != ErrorDictionary.None;
    /// <summary>In flight when the user stopped the run (brain 0053). Looks and counts like failed; this tells it apart.</summary>
    public bool Canceled => Failed && ExecutionResult.IsCanceledError(Error);
    public BeeOutcome Outcome => Failed ? BeeOutcome.Failed : SlowCalls > 0 ? BeeOutcome.Slow : BeeOutcome.Ok;
    public string Name => $"B{Sequence + 1}";
    /// <summary>How many times its typical duration the bee's worst call took (brain 0041); kept in one byte (<see cref="RatioCode"/>).</summary>
    public double Ratio => SlowCallRule.Decode(RatioCode);
    /// <summary>The colour step (0 pure green to <see cref="SlowCallRule.MaxStep"/> full amber). A slow bee is always full amber.</summary>
    public int Tint => SlowCalls > 0 ? SlowCallRule.MaxStep : SlowCallRule.Step(Ratio);
}

/// <summary>Calls and log lines of one bee. Only kept for a limited number of bees per scenario (<see cref="RunStoreOptions"/>); log lines are generated on first use.</summary>
public sealed class BeeDetail(int sequence, int entry, IReadOnlyList<FakeCall> calls, Func<IReadOnlyList<FakeLogEntry>> makeLogs, IReadOnlyList<RecordedStepVisit>? stepVisits = null, string? traceId = null)
{
    /// <summary>The bee's distributed trace ID (brain 0063): one trace per bee, the ID of every call's <c>traceparent</c>. Null when the run was made without tracing.</summary>
    public string? TraceId { get; } = traceId;
    private IReadOnlyList<FakeLogEntry>? logs;
    public int Sequence { get; } = sequence;
    public int Entry { get; } = entry;
    public IReadOnlyList<FakeCall> Calls { get; } = calls;
    public IReadOnlyList<FakeLogEntry> Logs => logs ??= makeLogs();
    /// <summary>Captured union step record payloads per visit (brain 0056); null for scenarios without steps or fake data.</summary>
    public IReadOnlyList<RecordedStepVisit>? StepVisits { get; } = stepVisits;
    public bool Evicted { get; internal set; }
    internal bool Indexed { get; set; }
}

/// <summary>Counters of one scenario entry at one moment (immutable copy).</summary>
public sealed record ScenarioView(int Finished, int Failed, int SlowBees, int SlowCalls, int InFlight, int Starts);

/// <summary>
/// A bee that is being executed right now (brain 0018). Its outcome is not known yet; <see cref="Calls"/> is the whole playthrough, so a
/// reader may only show the calls whose time has come (offset within the elapsed time).
/// </summary>
public sealed record RunningBee(int Sequence, int Entry, double StartedAt, IReadOnlyList<FakeCall> Calls, int CurrentStep = -1, int CurrentRep = 0, IReadOnlyList<RecordedStepVisit>? StepVisits = null)
{
    public string Name => $"B{Sequence + 1}";
}

/// <summary>
/// A program of a run, the preflight (before the scenarios) or the shutdown program (always at the end, brain 0052). <see cref="State"/> is "Pending"
/// (not started yet), "Running", "Succeeded" or "Failed". A shutdown failure shows on its own and does not change the scenarios' results.
/// <see cref="Logs"/> are the program's output lines, <see cref="Error"/> the failure text.
/// </summary>
public sealed record ProgramRun(string State, string Name, string? Error, IReadOnlyList<string> Logs)
{
    public bool IsRunning => State == "Running";
    public bool IsFailed => State == "Failed";
    public bool IsDone => State is "Succeeded" or "Failed";
}

/// <summary>Immutable view of the run for the pages. Arrays are small; the bulk data sits in <see cref="Store"/> and is read up to the counts here.</summary>
public sealed record RunSnapshot(
    FakeRunState State,
    double Elapsed,
    LoadPlan Plan,
    IReadOnlyList<string> Labels,
    ScenarioView[] Scenarios,
    RunStore Store,
    IReadOnlyList<RunningBee>[]? BeesInFlight = null,
    RuntimeDataSnapshot? Runtime = null,
    ProgramRun? Shutdown = null,
    ProgramRun? Preflight = null,
    IReadOnlyList<ScenarioSteps>? Steps = null,
    RunViewMode ViewMode = RunViewMode.IdlePlan,
    string Title = "",
    DateTimeOffset? StartedUtc = null)
{
    /// <summary>The declared steps of a scenario entry (brain 0056); <see cref="ScenarioSteps.None"/> when it has none.</summary>
    public ScenarioSteps StepsOf(int entry) => Steps is not null && entry >= 0 && entry < Steps.Count ? Steps[entry] : ScenarioSteps.None;

    /// <summary>True while a run is active (running or paused).</summary>
    public bool Running => State is FakeRunState.Running or FakeRunState.Paused;
    public bool Paused => State == FakeRunState.Paused;
    public int Count => Plan.Scenarios.Count;

    public bool IsHistorical => ViewMode == RunViewMode.HistoricalRun;
    public bool IsLiveRun => ViewMode == RunViewMode.LiveRun;
    public bool IsIdlePlan => ViewMode == RunViewMode.IdlePlan;
    /// <summary>True when the user may edit the plan (IdlePlan or FinishedRun); false during LiveRun or HistoricalRun.</summary>
    public bool CanEditPlan => ViewMode is RunViewMode.IdlePlan or RunViewMode.FinishedRun;
    public bool IsPlanReadOnly => !CanEditPlan;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? "New Plan" : Title;
}
