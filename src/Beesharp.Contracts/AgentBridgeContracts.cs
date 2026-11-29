namespace Beesharp.Contracts;

// Wire format for the harness-agnostic agent bridge (brain 0076) and chat view cards (brain 0049).
// Plain records serialized with web JSON defaults. Human-facing numbers in view cards and UI context
// are 1-based (bee 12 = "B12", entry 1 = first scenario entry), matching the UI.

/// <summary>What an agent action changed on the server, so the client can refresh the editor, environments, scripts, or run.</summary>
public static class ChangedAreas
{
    /// <summary>Indicates the Live load plan was modified.</summary>
    public const string Plan = "plan";

    /// <summary>Indicates saved presets were created, updated, or deleted.</summary>
    public const string Presets = "presets";

    /// <summary>Indicates environments were created, updated, or deleted.</summary>
    public const string Environments = "environments";

    /// <summary>Indicates scenario scripts were created, updated, or deleted.</summary>
    public const string Scripts = "scripts";

    /// <summary>Indicates preflight or shutdown scripts were created, updated, or deleted.</summary>
    public const string Preflights = "preflights";

    /// <summary>Indicates a load test run was started or stopped.</summary>
    public const string Run = "run";
}

/// <summary>Discriminator values for <see cref="AssistantItemDto.Type"/>.</summary>
public static class AssistantItemTypes
{
    /// <summary>Plain assistant prose item (<see cref="AssistantItemDto.Text"/> is set).</summary>
    public const string Text = "text";

    /// <summary>Tool activity chip item (<see cref="AssistantItemDto.Tool"/> is set).</summary>
    public const string Tool = "tool";

    /// <summary>Rich preview card item (<see cref="AssistantItemDto.View"/> is set).</summary>
    public const string View = "view";
}

/// <summary>
/// One entry rendered inside an assistant reply bubble. Exactly one of <see cref="Text"/>, <see cref="Tool"/>,
/// or <see cref="View"/> is set, named by <see cref="Type"/> (<see cref="AssistantItemTypes"/>).
/// </summary>
/// <param name="Type">Item type discriminator from <see cref="AssistantItemTypes"/>.</param>
/// <param name="Text">Markdown or plain text response when <see cref="Type"/> is <see cref="AssistantItemTypes.Text"/>.</param>
/// <param name="Tool">Tool execution summary when <see cref="Type"/> is <see cref="AssistantItemTypes.Tool"/>.</param>
/// <param name="View">Interactive preview card when <see cref="Type"/> is <see cref="AssistantItemTypes.View"/>.</param>
public sealed record AssistantItemDto(string Type, string? Text = null, ToolActivityDto? Tool = null, ViewItemDto? View = null);

/// <summary>Optional tool activity chip displayed inside a reply.</summary>
/// <param name="Id">Unique tool call identifier within the turn.</param>
/// <param name="Name">Tool or command name.</param>
/// <param name="Summary">Short one-line description of what was executed.</param>
/// <param name="Ok"><c>true</c> if the action succeeded; <c>false</c> if it failed.</param>
/// <param name="Changes"><c>true</c> if the action mutated server state; <c>false</c> for read-only calls.</param>
/// <param name="Area">Optional area from <see cref="ChangedAreas"/> affected by the action.</param>
/// <param name="InputJson">Serialized JSON arguments, if captured.</param>
/// <param name="OutputJson">Serialized JSON result, if captured.</param>
/// <param name="Link">Optional UI navigation target when the user clicks the activity chip.</param>
public sealed record ToolActivityDto(
    string Id,
    string Name,
    string Summary,
    bool Ok,
    bool Changes,
    string? Area,
    string? InputJson,
    string? OutputJson,
    ChipLinkDto? Link = null);

/// <summary>Where a chip or card leads: <c>editor</c>, <c>calls</c>, <c>logs</c>, <c>bee</c>, <c>run</c>, <c>environments</c>, or <c>scripts</c>.</summary>
/// <param name="Target">Destination UI route or view identifier.</param>
/// <param name="Query">Optional filter and selection query parameters for the destination view.</param>
public sealed record ChipLinkDto(string Target, ViewQueryDto? Query = null);

/// <summary>The query behind a view card so the client can re-query live data. Numbers are 1-based like the UI.</summary>
/// <param name="RunId">Target run identifier, or <c>null</c> for the current or latest run.</param>
/// <param name="Entry">1-based scenario entry number to filter by.</param>
/// <param name="Bee">1-based bee number to select or filter by.</param>
/// <param name="Outcome">Outcome filter such as <c>all</c>, <c>ok</c>, <c>slow</c>, or <c>failed</c>.</param>
/// <param name="Levels">Log level names to filter by.</param>
/// <param name="Search">Substring filter for log messages or endpoint names.</param>
/// <param name="FailedBees">When <c>true</c>, restricts results to failed bees.</param>
/// <param name="SlowBees">When <c>true</c>, restricts results to slow bees.</param>
/// <param name="Endpoint">Normalized endpoint name (e.g., <c>GET /orders/{id}</c>) to inspect.</param>
/// <param name="MinMs">Minimum call duration threshold in milliseconds.</param>
public sealed record ViewQueryDto(
    string? RunId = null,
    int? Entry = null,
    int? Bee = null,
    string? Outcome = null,
    IReadOnlyList<string>? Levels = null,
    string? Search = null,
    bool? FailedBees = null,
    bool? SlowBees = null,
    string? Endpoint = null,
    double? MinMs = null);

/// <summary>Discriminator values for <see cref="ViewItemDto.Kind"/>.</summary>
public static class ViewKinds
{
    /// <summary>Preview card showing matching log lines.</summary>
    public const string Logs = "logs";

    /// <summary>Preview card listing bees filtered by outcome or entry.</summary>
    public const string Bees = "bees";

    /// <summary>Preview card showing a single bee and its call waterfall.</summary>
    public const string Bee = "bee";

    /// <summary>Preview card showing slow/failing endpoints or individual call samples.</summary>
    public const string Calls = "calls";

    /// <summary>Preview card summarizing a single scenario entry and its first bees.</summary>
    public const string Scenario = "scenario";

    /// <summary>Preview card summarizing an entire run and its scenario entries.</summary>
    public const string Run = "run";

    /// <summary>Preview card showing a diff of changes made to the Live plan.</summary>
    public const string PlanChanges = "plan-changes";

    /// <summary>Preview card plotting a hand-picked set of bees on a shared timeline.</summary>
    public const string Timeline = "timeline";
}

/// <summary>A small custom card in the chat (brain 0049).</summary>
/// <param name="Kind">Card kind discriminator from <see cref="ViewKinds"/>.</param>
/// <param name="Title">Display heading shown at the top of the card.</param>
/// <param name="Query">Query parameters used by the client to drill down into the full data.</param>
/// <param name="Total">Total number of matching items on the server before preview truncation.</param>
/// <param name="Logs">Preview log lines when <see cref="Kind"/> is <see cref="ViewKinds.Logs"/>.</param>
/// <param name="Bees">Preview bees when <see cref="Kind"/> is <see cref="ViewKinds.Bees"/>, <see cref="ViewKinds.Scenario"/>, or <see cref="ViewKinds.Timeline"/>.</param>
/// <param name="Bee">Single bee detail and call waterfall when <see cref="Kind"/> is <see cref="ViewKinds.Bee"/>.</param>
/// <param name="Run">Run summary when <see cref="Kind"/> is <see cref="ViewKinds.Run"/> or <see cref="ViewKinds.Scenario"/>.</param>
/// <param name="Changes">Plan diff entries when <see cref="Kind"/> is <see cref="ViewKinds.PlanChanges"/>.</param>
/// <param name="EntryLabels">Ordered labels of scenario entries in the referenced run.</param>
/// <param name="CallEndpoints">Endpoint summaries when <see cref="Kind"/> is <see cref="ViewKinds.Calls"/>.</param>
/// <param name="CallSamples">Individual call samples for a selected endpoint when <see cref="Kind"/> is <see cref="ViewKinds.Calls"/>.</param>
public sealed record ViewItemDto(
    string Kind,
    string Title,
    ViewQueryDto Query,
    long Total = 0,
    IReadOnlyList<ViewLogLineDto>? Logs = null,
    IReadOnlyList<ViewBeeDto>? Bees = null,
    ViewBeeDetailDto? Bee = null,
    ViewRunDto? Run = null,
    IReadOnlyList<ViewPlanChangeDto>? Changes = null,
    IReadOnlyList<string>? EntryLabels = null,
    IReadOnlyList<ViewCallEndpointDto>? CallEndpoints = null,
    IReadOnlyList<ViewCallSampleDto>? CallSamples = null);

/// <summary>A single log line preview displayed inside a logs view card.</summary>
/// <param name="Bee">1-based bee number that emitted the log line.</param>
/// <param name="BeeName">Display label for the bee (for example, <c>B12</c>).</param>
/// <param name="Entry">1-based scenario entry number.</param>
/// <param name="AtSeconds">Elapsed run time in seconds when the log line was recorded.</param>
/// <param name="Level">Log severity level.</param>
/// <param name="Message">Formatted log message text (bounded for preview).</param>
/// <param name="Exception">Optional exception details associated with the log line.</param>
public sealed record ViewLogLineDto(
    int Bee,
    string BeeName,
    int Entry,
    double AtSeconds,
    string Level,
    string Message,
    string? Exception);

/// <summary>A bee in a list or on the timeline.</summary>
/// <param name="Bee">1-based bee number.</param>
/// <param name="Entry">1-based scenario entry number.</param>
/// <param name="EntryLabel">Display label of the scenario entry.</param>
/// <param name="StartedAt">Start offset in seconds from the beginning of the run.</param>
/// <param name="DurationMs">Total execution duration of the bee in milliseconds.</param>
/// <param name="StatusCode">Representative HTTP status code if recorded, or <c>null</c>.</param>
/// <param name="Outcome">Execution outcome: <c>ok</c>, <c>slow</c>, or <c>failed</c>.</param>
/// <param name="Error">Error summary if the bee failed, or <c>null</c>.</param>
/// <param name="Note">Optional short agent annotation explaining why this bee was highlighted.</param>
public sealed record ViewBeeDto(
    int Bee,
    int Entry,
    string EntryLabel,
    double StartedAt,
    double DurationMs,
    int? StatusCode,
    string Outcome,
    string? Error,
    string? Note = null);

/// <summary>A single recorded HTTP or operation call inside a bee's waterfall.</summary>
/// <param name="Name">Operation or step name for the call.</param>
/// <param name="OffsetMs">Start offset in milliseconds relative to the start of the bee.</param>
/// <param name="DurationMs">Duration of the call in milliseconds.</param>
/// <param name="StatusCode">HTTP status code returned by the call, or <c>null</c> if unavailable.</param>
/// <param name="Error">Error message if the call failed, or <c>null</c>.</param>
/// <param name="Endpoint">Normalized endpoint template, if applicable.</param>
/// <param name="IsSlow"><c>true</c> if the call exceeded the slow-call threshold.</param>
public sealed record ViewCallDto(string Name, double OffsetMs, double DurationMs, int? StatusCode, string? Error, string? Endpoint = null, bool IsSlow = false);

/// <summary>Aggregated timing and failure statistics for a single normalized endpoint.</summary>
/// <param name="Endpoint">Normalized endpoint name.</param>
/// <param name="Method">HTTP method name.</param>
/// <param name="TotalCount">Total number of calls observed for this endpoint.</param>
/// <param name="SlowCount">Number of calls classified as slow.</param>
/// <param name="FailedCount">Number of calls that failed.</param>
/// <param name="TypicalMs">Typical (median/baseline) call duration in milliseconds.</param>
/// <param name="P95Ms">95th percentile call duration in milliseconds.</param>
/// <param name="MaxMs">Maximum observed call duration in milliseconds.</param>
/// <param name="SlowThresholdMs">Effective slow-call threshold in milliseconds.</param>
/// <param name="HasCustomThreshold"><c>true</c> if a custom slow threshold is configured for this endpoint.</param>
public sealed record ViewCallEndpointDto(
    string Endpoint,
    string Method,
    long TotalCount,
    long SlowCount,
    long FailedCount,
    double TypicalMs,
    double P95Ms,
    double MaxMs,
    double SlowThresholdMs,
    bool HasCustomThreshold);

/// <summary>An individual call sample shown when inspecting a specific endpoint in a calls view card.</summary>
/// <param name="Bee">1-based bee number that executed the call.</param>
/// <param name="Entry">1-based scenario entry number.</param>
/// <param name="EntryLabel">Display label of the scenario entry.</param>
/// <param name="AtSeconds">Elapsed run time in seconds when the call occurred.</param>
/// <param name="DurationMs">Call duration in milliseconds.</param>
/// <param name="StatusCode">HTTP status code returned by the call, or <c>null</c>.</param>
/// <param name="Error">Error message if the call failed, or <c>null</c>.</param>
/// <param name="IsSlow"><c>true</c> if the call was classified as slow.</param>
/// <param name="Ratio">Slowness ratio relative to the typical duration, or <c>null</c>.</param>
/// <param name="Url">Concrete request URL (bounded for preview).</param>
public sealed record ViewCallSampleDto(
    int Bee,
    int Entry,
    string EntryLabel,
    double AtSeconds,
    double DurationMs,
    int? StatusCode,
    string? Error,
    bool IsSlow,
    double? Ratio,
    string Url);

/// <summary>Detailed view payload for a single bee and its recorded calls.</summary>
/// <param name="Bee">Summary metadata for the bee.</param>
/// <param name="Calls">Bounded list of calls executed by the bee.</param>
public sealed record ViewBeeDetailDto(ViewBeeDto Bee, IReadOnlyList<ViewCallDto> Calls);

/// <summary>Execution figures for a single scenario entry within a run.</summary>
/// <param name="Entry">1-based scenario entry number.</param>
/// <param name="Label">Display label for the scenario entry.</param>
/// <param name="Starts">Total number of bee executions started.</param>
/// <param name="Finished">Total number of bee executions finished.</param>
/// <param name="InFlight">Number of bee executions currently in flight.</param>
/// <param name="Failed">Number of failed bee executions.</param>
/// <param name="SlowBees">Number of finished bees with at least one slow call.</param>
/// <param name="Dropped">Number of scheduled starts dropped due to concurrency limits.</param>
/// <param name="BeesPerMinute">Configured or effective arrival rate in bees per minute.</param>
public sealed record ViewEntryDto(
    int Entry,
    string Label,
    int Starts,
    int Finished,
    int InFlight,
    int Failed,
    int SlowBees,
    int Dropped,
    double BeesPerMinute);

/// <summary>Summary snapshot of a run displayed in a run or scenario view card.</summary>
/// <param name="RunId">Unique run identifier.</param>
/// <param name="State">Current run lifecycle state.</param>
/// <param name="ElapsedSeconds">Elapsed run duration in seconds.</param>
/// <param name="TotalBees">Total bees executed in the run.</param>
/// <param name="FailedBees">Total failed bees in the run.</param>
/// <param name="SlowBees">Total slow bees in the run.</param>
/// <param name="TotalLogs">Total log lines recorded in the run.</param>
/// <param name="Entries">Per-entry figures included in the card.</param>
public sealed record ViewRunDto(
    string RunId,
    string State,
    double ElapsedSeconds,
    int TotalBees,
    int FailedBees,
    int SlowBees,
    long TotalLogs,
    IReadOnlyList<ViewEntryDto> Entries);

/// <summary>Describes one difference between two versions of a load plan.</summary>
/// <param name="What">Change kind: <c>added</c>, <c>removed</c>, or <c>changed</c>.</param>
/// <param name="Entry">1-based scenario entry number, or <c>0</c> for plan-wide settings.</param>
/// <param name="Label">Display label of the changed entry or <c>"Plan settings"</c>.</param>
/// <param name="Details">Short human-readable lines describing individual property changes.</param>
public sealed record ViewPlanChangeDto(string What, int Entry, string Label, IReadOnlyList<string> Details);

// ---------- Read-only run summary & bee query DTOs (GET /api/runs/{id}/summary and /bees) ----------

/// <summary>Figures of one scenario entry in a run (0-based <see cref="Entry"/>).</summary>
/// <param name="Entry">0-based scenario entry index.</param>
/// <param name="Label">Display label of the scenario entry.</param>
/// <param name="Starts">Total bees started for this entry.</param>
/// <param name="Finished">Total bees that have completed.</param>
/// <param name="InFlight">Bees currently running.</param>
/// <param name="Failed">Bees that failed or were canceled.</param>
/// <param name="SlowBees">Bees classified as slow.</param>
/// <param name="SlowCalls">Total slow calls made by bees of this entry.</param>
/// <param name="Dropped">Bees dropped due to concurrency limits.</param>
/// <param name="BeesPerMinute">Configured target spawn rate in bees per minute.</param>
public sealed record RunEntryFiguresDto(
    int Entry,
    string Label,
    int Starts,
    int Finished,
    int InFlight,
    int Failed,
    int SlowBees,
    int SlowCalls,
    int Dropped,
    double BeesPerMinute);

/// <summary>Summary snapshot returned by <c>GET /api/runs/{id}/summary</c>.</summary>
/// <param name="RunId">Unique run identifier.</param>
/// <param name="State">Lifecycle state of the run.</param>
/// <param name="ElapsedSeconds">Elapsed duration of the run in seconds.</param>
/// <param name="StartedUtc">UTC start timestamp of the run.</param>
/// <param name="TotalBees">Total bees executed or started.</param>
/// <param name="FailedBees">Number of failed or canceled bees.</param>
/// <param name="SlowBees">Number of slow bees.</param>
/// <param name="TotalLogs">Total log lines recorded for the run.</param>
/// <param name="Error">Optional run-level error message.</param>
/// <param name="Entries">Per-entry execution figures ordered by 0-based entry index.</param>
/// <param name="PreflightState">Optional preflight execution state.</param>
/// <param name="PreflightError">Optional error produced by the preflight script.</param>
public sealed record RunSummaryDto(
    string RunId,
    string State,
    double ElapsedSeconds,
    DateTimeOffset StartedUtc,
    int TotalBees,
    int FailedBees,
    int SlowBees,
    long TotalLogs,
    string? Error,
    IReadOnlyList<RunEntryFiguresDto> Entries,
    string? PreflightState = null,
    string? PreflightError = null);

/// <summary>Compact bee summary returned by <c>GET /api/runs/{id}/bees</c> (0-based indexes).</summary>
/// <param name="Sequence">0-based bee sequence number within the run.</param>
/// <param name="Entry">0-based scenario entry index.</param>
/// <param name="StartedAt">Start offset in seconds from the start of the run.</param>
/// <param name="DurationMs">Total bee duration in milliseconds.</param>
/// <param name="StatusCode">Optional final or primary status code.</param>
/// <param name="Bytes">Total bytes transferred by the bee.</param>
/// <param name="Error">Error message if the bee failed, or <see langword="null"/>.</param>
/// <param name="SlowCalls">Number of slow calls made by this bee.</param>
/// <param name="FailedStep">0-based index of the step that failed, or <c>-1</c> if none.</param>
/// <param name="FailedRep">0-based repetition index of the failed step, or <c>-1</c> if none.</param>
public sealed record RunBeeDto(
    int Sequence,
    int Entry,
    double StartedAt,
    double DurationMs,
    int? StatusCode,
    long Bytes,
    string? Error,
    int SlowCalls,
    int FailedStep = -1,
    int FailedRep = -1)
{
    /// <summary>Outcome classification string (<c>failed</c>, <c>slow</c>, or <c>ok</c>).</summary>
    public string Outcome => Error is not null ? "failed" : SlowCalls > 0 ? "slow" : "ok";
}

/// <summary>Paged bee listing returned by <c>GET /api/runs/{id}/bees</c>.</summary>
/// <param name="Total">Total number of matching bees.</param>
/// <param name="Items">Requested page of compact bee records.</param>
public sealed record RunBeePageDto(long Total, IReadOnlyList<RunBeeDto> Items);

// ---------- Agent bridge session contracts (/api/agent/*, brain 0076) ----------

/// <summary>A clickable follow-up action button rendered below an agent reply (like <c>It.action()</c>).</summary>
/// <param name="Id">Short stable action identifier returned to the agent when clicked.</param>
/// <param name="Label">Button label displayed to the user.</param>
public sealed record AgentActionButtonDto(string Id, string Label);

/// <summary>Request body for <c>POST /api/agent/sessions</c>.</summary>
/// <param name="Label">Optional human-readable label for the connecting harness (e.g., <c>Antigravity</c>).</param>
/// <param name="ReadOnly">When <c>true</c>, marks the session as read-only for shared servers.</param>
public sealed record CreateAgentSessionRequest(string? Label = null, bool ReadOnly = false);

/// <summary>Response of <c>POST /api/agent/sessions</c> and <c>POST /api/agent/sessions/local</c>.</summary>
/// <param name="SessionId">Unique session identifier.</param>
/// <param name="Token">Secret bearer token authorizing both browser and CLI for this session.</param>
/// <param name="ReadOnly">Whether this session is restricted to read-only operations.</param>
/// <param name="Connected">Whether an agent CLI is currently connected to this session.</param>
/// <param name="AgentLabel">Optional label of the connected harness.</param>
/// <param name="CreatedUtc">UTC timestamp when the session was created.</param>
public sealed record AgentSessionCreatedDto(
    string SessionId,
    string Token,
    bool ReadOnly,
    bool Connected,
    string? AgentLabel,
    DateTimeOffset CreatedUtc);

/// <summary>Response of <c>GET /api/agent/sessions/{id}/status</c>.</summary>
/// <param name="SessionId">Unique session identifier.</param>
/// <param name="Connected">Whether an agent CLI is currently attached.</param>
/// <param name="AgentLabel">Display name of the connected harness, or <c>null</c>.</param>
/// <param name="ReadOnly">Whether this session is read-only.</param>
/// <param name="ActiveTurnId">Identifier of the currently active browser turn, or <c>null</c> when idle.</param>
/// <param name="LastActivityUtc">UTC timestamp of the last activity in this session.</param>
public sealed record AgentSessionStatusDto(
    string SessionId,
    bool Connected,
    string? AgentLabel,
    bool ReadOnly,
    string? ActiveTurnId,
    DateTimeOffset LastActivityUtc);

/// <summary>Snapshot of what the user is currently viewing in the Beesharp browser (domain IDs, never raw HTML).</summary>
/// <param name="Page">Current relative route and query string (e.g., <c>/scenario/1?bee=42</c>).</param>
/// <param name="RunId">Currently loaded run identifier, if any.</param>
/// <param name="Entry">1-based scenario entry number currently viewed, if any.</param>
/// <param name="Bee">1-based bee number currently selected, if any.</param>
/// <param name="Tab">Active bee detail tab (<c>steps</c>, <c>logs</c>, or <c>calls</c>), if any.</param>
/// <param name="Call">Selected <c>CallKey</c> on the Calls page, if any.</param>
/// <param name="Endpoint">Selected normalized endpoint on the Calls page, if any.</param>
/// <param name="Targets">Bounded list of mounted <c>data-ui-target</c> domain IDs visible on the page.</param>
public sealed record AgentUiContextDto(
    string Page,
    string? RunId = null,
    int? Entry = null,
    int? Bee = null,
    string? Tab = null,
    string? Call = null,
    string? Endpoint = null,
    IReadOnlyList<string>? Targets = null);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/messages</c> (browser → agent).</summary>
/// <param name="Text">User prompt or action label sent from the browser.</param>
/// <param name="ActionId">Optional structured action identifier when triggered by a card action button.</param>
/// <param name="Context">Current browser UI context snapshot.</param>
public sealed record AgentUserMessageRequest(string Text, string? ActionId = null, AgentUiContextDto? Context = null);

/// <summary>Response of <c>POST /api/agent/sessions/{id}/messages</c>.</summary>
/// <param name="TurnId">Identifier of the turn associated with this message.</param>
/// <param name="EventSeq">Monotonic event sequence number queued for the agent.</param>
/// <param name="Queued">Always <c>true</c> when accepted.</param>
public sealed record AgentUserMessageResponse(string TurnId, long EventSeq, bool Queued);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/cancel</c>.</summary>
/// <param name="TurnId">Optional turn identifier to cancel; defaults to the currently active turn.</param>
public sealed record AgentCancelRequest(string? TurnId = null);

/// <summary>Response of <c>POST /api/agent/sessions/{id}/cancel</c>.</summary>
/// <param name="Canceled"><c>true</c> if a turn was marked canceled.</param>
/// <param name="TurnId">Identifier of the canceled turn, or <c>null</c> if none was active.</param>
public sealed record AgentCancelResponse(bool Canceled, string? TurnId);

/// <summary>Discriminator values for <see cref="AgentEventDto.Type"/> (browser → agent events).</summary>
public static class AgentEventTypes
{
    /// <summary>Free-text chat message typed in the Beesharp browser.</summary>
    public const string Message = "message";

    /// <summary>Structured action button clicked on an agent reply card.</summary>
    public const string Action = "action";

    /// <summary>User clicked Stop in the Beesharp browser to cancel the active turn.</summary>
    public const string Cancel = "cancel";
}

/// <summary>One event delivered from the Beesharp browser to the connected agent CLI.</summary>
/// <param name="Seq">Monotonic sequence number within the session.</param>
/// <param name="Type">Event kind from <see cref="AgentEventTypes"/>.</param>
/// <param name="TurnId">Turn identifier associated with this event.</param>
/// <param name="TimestampUtc">UTC timestamp when the event was recorded.</param>
/// <param name="Text">User message text or action label, if applicable.</param>
/// <param name="ActionId">Structured action identifier when <see cref="Type"/> is <see cref="AgentEventTypes.Action"/>.</param>
/// <param name="Context">Browser UI context at the moment of the event.</param>
/// <param name="Source">Trust-boundary tag identifying this event as external UI input (<c>beesharp-ui</c>).</param>
public sealed record AgentEventDto(
    long Seq,
    string Type,
    string? TurnId,
    DateTimeOffset TimestampUtc,
    string? Text = null,
    string? ActionId = null,
    AgentUiContextDto? Context = null,
    string Source = "beesharp-ui");

/// <summary>Response of <c>GET /api/agent/sessions/{id}/events</c>.</summary>
/// <param name="Events">Events with sequence greater than the requested cursor.</param>
/// <param name="LastSeq">Highest sequence number seen so far in this session.</param>
/// <param name="ActiveTurnId">Currently active turn identifier, or <c>null</c> when idle.</param>
/// <param name="Canceled"><c>true</c> if the active turn was canceled.</param>
public sealed record AgentEventsResponse(
    IReadOnlyList<AgentEventDto> Events,
    long LastSeq,
    string? ActiveTurnId,
    bool Canceled);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/connect</c>.</summary>
/// <param name="Label">Optional display name of the connecting harness (e.g., <c>Antigravity</c> or <c>VS Code</c>).</param>
public sealed record AgentConnectRequest(string? Label = null);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/reply</c> (agent → browser).</summary>
/// <param name="Text">Markdown response text to display in the chat panel.</param>
/// <param name="TurnId">Optional turn identifier this reply answers; rejected if that turn was canceled.</param>
/// <param name="Cards">Pre-built view cards to render below the prose.</param>
/// <param name="CardSpecs">Short server-resolved card specifications (e.g. <c>bee:run_id:42</c>, <c>run:run_id</c>, <c>logs:run_id</c>, <c>calls:run_id</c>, <c>timeline:run_id:1,2,3</c>).</param>
/// <param name="Buttons">Optional clickable follow-up action buttons rendered below the reply.</param>
/// <param name="Changed">Optional <see cref="ChangedAreas"/> values modified so the browser refreshes live state.</param>
/// <param name="Done">When <c>true</c> (default), marks the turn complete and clears the browser's thinking indicator.</param>
public sealed record AgentReplyRequest(
    string? Text = null,
    string? TurnId = null,
    IReadOnlyList<ViewItemDto>? Cards = null,
    IReadOnlyList<string>? CardSpecs = null,
    IReadOnlyList<AgentActionButtonDto>? Buttons = null,
    IReadOnlyList<string>? Changed = null,
    bool Done = true);

/// <summary>Response of <c>POST /api/agent/sessions/{id}/reply</c>.</summary>
/// <param name="Accepted"><c>true</c> if the reply was delivered to the browser; <c>false</c> if rejected (for example, turn canceled).</param>
/// <param name="Canceled"><c>true</c> if the target turn was canceled by the user.</param>
/// <param name="TurnId">Effective turn identifier.</param>
/// <param name="PendingEvents">Any newer unread browser events queued while the agent was working.</param>
/// <param name="Error">Optional explanation when <see cref="Accepted"/> is <c>false</c>.</param>
public sealed record AgentReplyResponse(
    bool Accepted,
    bool Canceled,
    string? TurnId,
    IReadOnlyList<AgentEventDto> PendingEvents,
    string? Error = null);

/// <summary>Discriminator values for <see cref="AgentUiCommandRequest.Kind"/>.</summary>
public static class AgentUiCommandKinds
{
    /// <summary>Navigate the browser to a relative Beesharp URL.</summary>
    public const string Navigate = "navigate";

    /// <summary>Spotlight a semantic <c>data-ui-target</c> element on the page.</summary>
    public const string Highlight = "highlight";
}

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/ui</c> (agent → browser UI command).</summary>
/// <param name="Kind">Command kind from <see cref="AgentUiCommandKinds"/>.</param>
/// <param name="TurnId">Optional turn identifier; rejected if that turn was canceled.</param>
/// <param name="Url">Relative destination URL when <see cref="Kind"/> is <see cref="AgentUiCommandKinds.Navigate"/>.</param>
/// <param name="Target">Semantic <c>data-ui-target</c> domain ID when <see cref="Kind"/> is <see cref="AgentUiCommandKinds.Highlight"/>.</param>
/// <param name="Label">Optional short heading displayed on the highlighted popover.</param>
/// <param name="Body">Optional multi-line detail text displayed inside the highlight popover.</param>
/// <param name="DurationMs">Optional spotlight duration in milliseconds (default 5000).</param>
/// <param name="Open">When <c>true</c> on a highlight command, instructs the browser to navigate to the target's owning route first if needed.</param>
/// <param name="RunId">Optional run identifier to load in the browser before navigating or highlighting.</param>
public sealed record AgentUiCommandRequest(
    string Kind,
    string? TurnId = null,
    string? Url = null,
    string? Target = null,
    string? Label = null,
    int? DurationMs = null,
    bool Open = false,
    string? Body = null,
    string? RunId = null);

/// <summary>Acknowledgement sent by the browser to <c>POST /api/agent/sessions/{id}/ui/ack</c>.</summary>
/// <param name="CommandId">Unique identifier of the UI command being acknowledged.</param>
/// <param name="Found"><c>true</c> if the target element was found and highlighted (or navigation succeeded).</param>
/// <param name="Page">Current relative page URL in the browser.</param>
public sealed record AgentUiAckRequest(string CommandId, bool Found, string Page);

/// <summary>Response of <c>POST /api/agent/sessions/{id}/ui</c>.</summary>
/// <param name="Accepted"><c>true</c> if the command was dispatched.</param>
/// <param name="Canceled"><c>true</c> if the target turn was canceled.</param>
/// <param name="Found"><c>true</c> if the browser confirmed the target was found.</param>
/// <param name="Page">Current browser page reported in the acknowledgement, if available.</param>
/// <param name="Error">Optional error message when <see cref="Accepted"/> is <c>false</c>.</param>
public sealed record AgentUiCommandResponse(
    bool Accepted,
    bool Canceled,
    bool Found,
    string? Page = null,
    string? Error = null);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/screen</c> (browser reports current screen snapshot).</summary>
/// <param name="Screen">Current page, selection, and visible <c>data-ui-target</c> IDs.</param>
public sealed record AgentScreenReportRequest(AgentUiContextDto Screen);

/// <summary>Request body for <c>POST /api/agent/sessions/{id}/progress</c> (agent updates live status indicator in browser).</summary>
/// <param name="Message">Short status line shown next to the browser's thinking indicator (e.g. <c>Checking B67 trace…</c>).</param>
/// <param name="TurnId">Optional turn identifier; ignored if that turn was canceled.</param>
public sealed record AgentProgressRequest(string Message, string? TurnId = null);

/// <summary>Discriminator values for <see cref="AgentBrowserEventDto.Type"/> (server → browser SSE events).</summary>
public static class AgentBrowserEventTypes
{
    /// <summary>Agent posted a reply with optional view cards and action buttons.</summary>
    public const string Reply = "reply";

    /// <summary>Agent requested browser navigation to a relative URL.</summary>
    public const string Navigate = "navigate";

    /// <summary>Agent requested spotlighting a <c>data-ui-target</c> element.</summary>
    public const string Highlight = "highlight";

    /// <summary>Session connection status changed (agent connected or disconnected).</summary>
    public const string Status = "status";

    /// <summary>Live progress update while the agent is working on a turn (e.g. received, inspecting trace).</summary>
    public const string Progress = "progress";

    /// <summary>Active turn was canceled.</summary>
    public const string Cancel = "cancel";

    /// <summary>Server requested a fresh screen snapshot from the browser.</summary>
    public const string ScreenRequest = "screen_request";
}

/// <summary>One stored entry in a session's chat transcript returned by <c>GET /api/agent/sessions/{id}/history</c>.</summary>
/// <param name="FromUser"><c>true</c> for a user message/action; <c>false</c> for an agent reply.</param>
/// <param name="Text">User prompt or agent markdown response.</param>
/// <param name="Cards">Optional view cards attached to an agent reply.</param>
/// <param name="Buttons">Optional clickable action buttons attached to an agent reply.</param>
/// <param name="Changed">Optional <see cref="ChangedAreas"/> values modified during the reply.</param>
/// <param name="TimestampUtc">UTC timestamp when the entry was recorded.</param>
public sealed record AgentTranscriptEntryDto(
    bool FromUser,
    string? Text,
    IReadOnlyList<ViewItemDto>? Cards = null,
    IReadOnlyList<AgentActionButtonDto>? Buttons = null,
    IReadOnlyList<string>? Changed = null,
    DateTimeOffset TimestampUtc = default);

/// <summary>Envelope pushed over <c>GET /api/agent/sessions/{id}/stream</c> SSE to the browser.</summary>
/// <param name="Type">Event discriminator from <see cref="AgentBrowserEventTypes"/>.</param>
/// <param name="CommandId">Optional command identifier for browser acknowledgements.</param>
/// <param name="TurnId">Optional turn identifier.</param>
/// <param name="Text">Optional reply markdown text.</param>
/// <param name="Cards">Optional view cards attached to a reply.</param>
/// <param name="Buttons">Optional clickable action buttons attached to a reply.</param>
/// <param name="Changed">Optional <see cref="ChangedAreas"/> values to refresh.</param>
/// <param name="Url">Optional navigation URL.</param>
/// <param name="Target">Optional highlight <c>data-ui-target</c> ID.</param>
/// <param name="Label">Optional highlight callout heading.</param>
/// <param name="Body">Optional multi-line highlight detail text.</param>
/// <param name="DurationMs">Optional highlight duration in milliseconds.</param>
/// <param name="Open">Optional auto-open flag for highlights.</param>
/// <param name="Connected">Optional connection status for <see cref="AgentBrowserEventTypes.Status"/>.</param>
/// <param name="AgentLabel">Optional harness display name for <see cref="AgentBrowserEventTypes.Status"/>.</param>
/// <param name="Done">When <c>true</c>, indicates the turn has finished.</param>
/// <param name="RunId">Optional run identifier to load before executing a navigate/highlight command.</param>
public sealed record AgentBrowserEventDto(
    string Type,
    string? CommandId = null,
    string? TurnId = null,
    string? Text = null,
    IReadOnlyList<ViewItemDto>? Cards = null,
    IReadOnlyList<AgentActionButtonDto>? Buttons = null,
    IReadOnlyList<string>? Changed = null,
    string? Url = null,
    string? Target = null,
    string? Label = null,
    int? DurationMs = null,
    bool Open = false,
    bool? Connected = null,
    string? AgentLabel = null,
    bool? Done = null,
    string? Body = null,
    string? RunId = null);
