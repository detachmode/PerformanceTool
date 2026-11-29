using Beesharp.Services;

namespace Beesharp.Cli.Agent;

/// <summary>Parsed options for <c>beesharp agent &lt;subcommand&gt;</c> (brain 0076).</summary>
public sealed record AgentOptions
{
    /// <summary>Server base URL (overrides <c>BEESHARP_URL</c> and saved profile).</summary>
    public string? Url { get; init; }
    /// <summary>Session identifier (overrides <c>BEESHARP_AGENT_SESSION</c> and saved profile).</summary>
    public string? SessionId { get; init; }
    /// <summary>Session bearer token (overrides <c>BEESHARP_AGENT_TOKEN</c> and saved profile).</summary>
    public string? Token { get; init; }
    /// <summary>Optional path to the saved session profile file (default: <c>~/.beesharp/agent-session.json</c>).</summary>
    public string? ProfilePath { get; init; }
    /// <summary>Harness label shown in the browser (for <c>connect</c>) or highlight heading (for <c>highlight</c>).</summary>
    public string? Label { get; init; }
    /// <summary>Optional multi-line detail body for <c>highlight</c>.</summary>
    public string? Body { get; init; }
    /// <summary>When true, requests a read-only session on <c>connect</c>.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>Total wait timeout in seconds for <c>wait</c> (<c>0</c> = wait indefinitely by re-polling every 60 s).</summary>
    public int TimeoutSeconds { get; init; } = 0;
    /// <summary>Optional event sequence cursor override for <c>wait</c> / <c>events</c>.</summary>
    public long? AfterSeq { get; init; }
    /// <summary>Reply text, navigation URL, or highlight target depending on subcommand.</summary>
    public string? Positional { get; init; }
    /// <summary>Optional turn identifier for <c>reply</c>, <c>navigate</c>, and <c>highlight</c>.</summary>
    public string? TurnId { get; init; }
    /// <summary>Optional run identifier to load in the browser before <c>navigate</c> or <c>highlight</c>.</summary>
    public string? RunId { get; init; }
    /// <summary>Card specs passed via <c>--card</c> on <c>reply</c>.</summary>
    public List<string> Cards { get; init; } = [];
    /// <summary>Action button labels passed via <c>--button</c> on <c>reply</c>.</summary>
    public List<string> Buttons { get; init; } = [];
    /// <summary>Changed areas passed via <c>--changed</c> on <c>reply</c>.</summary>
    public List<string> Changed { get; init; } = [];
    /// <summary>When true on <c>reply</c>, keeps the turn active (<c>done = false</c>).</summary>
    public bool Partial { get; init; }
    /// <summary>Optional spotlight duration in milliseconds for <c>highlight</c>.</summary>
    public int? DurationMs { get; init; }
    /// <summary>When true on <c>highlight</c>, instructs the browser to navigate to the target's owning page first.</summary>
    public bool Open { get; init; }
    /// <summary>When true, writes machine-readable JSON output.</summary>
    public bool Json { get; init; }
}

/// <summary>Hand-written parser and help text for <c>beesharp agent ...</c> (brain 0076).</summary>
public static class AgentArguments
{
    public const string AgentUsage = """
        beesharp agent - connect any AI harness to a live Beesharp browser session

        Usage:
          beesharp agent <subcommand> [options]

        Subcommands:
          connect     Pair this CLI with a running Beesharp server (auto-pairs on localhost)
          wait        Block until the next browser message, action click, or cancel event
          events      Read pending browser events without blocking
          screen      Show the browser's current page, selection, and visible targets
          reply       Send a markdown reply, view cards, and action buttons to the browser
          progress    Update the live status line shown while the agent is working
          navigate    Navigate the browser to a Beesharp page
          highlight   Spotlight a domain target (bee, call, step, endpoint, scenario)
          disconnect  Detach this CLI from the browser session

        Shared options (all subcommands):
          --url <server>      Beesharp server URL (env BEESHARP_URL or saved profile).
          --session <id>      Agent session ID (env BEESHARP_AGENT_SESSION or saved profile).
          --token <token>     Session bearer token (env BEESHARP_AGENT_TOKEN or saved profile).
          --profile <path>    Path to the saved session profile (default ~/.beesharp/agent-session.json).
          --json              Machine-readable JSON output.
          -h, --help          Show help.

        Run "beesharp agent <subcommand> --help" for subcommand options.
        """;

    public static string SubcommandUsage(string sub) => sub switch
    {
        "connect" => """
            beesharp agent connect - pair with a running Beesharp server

            Usage:
              beesharp agent connect [<url>] [--session <id> --token <token>] [--label <name>] [--readonly]

            Options:
              --label <name>      Display name shown in the browser (e.g. Antigravity, VS Code).
              --readonly          Request a read-only session (for shared servers).
              --url <server>      Server URL (can also be passed as the first positional argument).
              --session <id>      Existing browser session ID to attach to.
              --token <token>     Existing session bearer token.
              --profile <path>    Where to store the connection profile.
              --json              Print session details as JSON.
              -h, --help          This text.
            """,
        "wait" => """
            beesharp agent wait - wait for the next browser message, action click, or cancel event

            Usage:
              beesharp agent wait [--timeout <seconds>] [--after <seq>] [shared options]

            Options:
              --timeout <seconds> Total seconds to wait (0 = wait indefinitely until an event arrives; default 0).
              --after <seq>       Only return events after this sequence number (default: saved cursor).
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print JSON (default for wait).
              -h, --help          This text.
            """,
        "events" => """
            beesharp agent events - read pending browser events without blocking

            Usage:
              beesharp agent events [--after <seq>] [shared options]

            Options:
              --after <seq>       Only return events after this sequence number (default: saved cursor).
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print JSON.
              -h, --help          This text.
            """,
        "screen" => """
            beesharp agent screen - inspect what the user is currently viewing in Beesharp

            Usage:
              beesharp agent screen [shared options]

            Options:
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print JSON.
              -h, --help          This text.
            """,
        "reply" => """
            beesharp agent reply - send a reply, view cards, and action buttons to the browser

            Usage:
              beesharp agent reply <text> [--turn <id>] [--card <spec>...] [--button <label>...] [--changed <area>...] [--partial]

            Options:
              --turn <id>         Turn ID being answered (rejected if user clicked Stop).
              --card <spec>       Repeatable view card spec: bee:<run>:<n>, bees:<run>[:outcome], logs:<run>[:q],
                                  calls:<run>[:endpoint], run:<run>, timeline:<run>:<b1,b2,...>.
              --button <label>    Repeatable clickable action button shown under the reply (format: label or id=label).
              --changed <area>    Repeatable area to refresh in the UI (plan|presets|environments|scripts|preflights|run).
              --partial           Keep the turn active instead of marking it complete.
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print response JSON.
              -h, --help          This text.
            """,
        "progress" => """
            beesharp agent progress - update the live working status line in the browser

            Usage:
              beesharp agent progress <message> [--turn <id>] [shared options]

            Options:
              --turn <id>         Turn ID (ignored if canceled).
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print response JSON.
              -h, --help          This text.
            """,
        "navigate" => """
            beesharp agent navigate - navigate the browser to a Beesharp page

            Usage:
              beesharp agent navigate <url> [--run <id>] [--turn <id>] [shared options]

            Options:
              --run <id>          Load this historical run in the browser before navigating.
              --turn <id>         Turn ID (ignored if canceled).
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print response JSON.
              -h, --help          This text.
            """,
        "highlight" => """
            beesharp agent highlight - spotlight a domain target in the browser

            Usage:
              beesharp agent highlight <target> [--label <text>] [--body <text>] [--run <id>] [--duration <ms>] [--open] [--turn <id>]

            Targets:
              scenario:<n>, step:<entry>:<n>, bee:<seq>, call:<callKey>, endpoint:<name>, preflight, shutdown

            Options:
              --label <text>      Optional short heading displayed on the highlight popover.
              --body <text>       Optional multi-line detail text inside the highlight popover (supports Show more).
              --run <id>          Load this historical run in the browser before highlighting.
              --duration <ms>     Spotlight duration in milliseconds (default 5000).
              --open              Navigate to the target's owning page first if not visible.
              --turn <id>         Turn ID (ignored if canceled).
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print response JSON.
              -h, --help          This text.
            """,
        "disconnect" => """
            beesharp agent disconnect - detach from the browser session

            Usage:
              beesharp agent disconnect [shared options]

            Options:
              --url <server>      Beesharp server URL.
              --session <id>      Agent session ID.
              --token <token>     Session bearer token.
              --profile <path>    Saved session profile path.
              --json              Print response JSON.
              -h, --help          This text.
            """,
        _ => AgentUsage,
    };

    public static ParsedArguments Parse(IReadOnlyList<string> args)
    {
        if (args.Count < 2 || HeadlessArgumentParser.IsHelpFlag(args[1]) || args[1] == "help")
            return new(CliCommand.AgentHelp, HelpText: AgentUsage);

        var sub = args[1].ToLowerInvariant();
        var cmd = sub switch
        {
            "connect" => CliCommand.AgentConnect,
            "wait" => CliCommand.AgentWait,
            "events" => CliCommand.AgentEvents,
            "screen" => CliCommand.AgentScreen,
            "reply" => CliCommand.AgentReply,
            "progress" => CliCommand.AgentProgress,
            "navigate" => CliCommand.AgentNavigate,
            "highlight" => CliCommand.AgentHighlight,
            "disconnect" => CliCommand.AgentDisconnect,
            _ => CliCommand.Invalid,
        };
        if (cmd == CliCommand.Invalid)
            return new(CliCommand.Invalid, Error: $"Unknown agent subcommand '{args[1]}'.");

        string? url = null, sessionId = null, token = null, profile = null, label = null, body = null, turnId = null, runId = null, positional = null;
        bool readOnly = false, partial = false, open = false, json = false;
        int timeout = 0;
        int? durationMs = null;
        long? afterSeq = null;
        var cards = new List<string>();
        var buttons = new List<string>();
        var changed = new List<string>();

        for (var i = 2; i < args.Count; i++)
        {
            var a = args[i];
            if (HeadlessArgumentParser.IsHelpFlag(a))
                return new(CliCommand.AgentSubcommandHelp, HelpText: SubcommandUsage(sub));

            string? NextVal(string opt)
            {
                if (i + 1 >= args.Count) return null;
                return args[++i];
            }

            switch (a)
            {
                case "--url":
                    url = NextVal(a);
                    if (url is null) return Invalid("Missing value for --url.");
                    break;
                case "--session":
                    sessionId = NextVal(a);
                    if (sessionId is null) return Invalid("Missing value for --session.");
                    break;
                case "--token":
                    token = NextVal(a);
                    if (token is null) return Invalid("Missing value for --token.");
                    break;
                case "--profile":
                    profile = NextVal(a);
                    if (profile is null) return Invalid("Missing value for --profile.");
                    break;
                case "--label":
                    label = NextVal(a);
                    if (label is null) return Invalid("Missing value for --label.");
                    break;
                case "--body":
                    body = NextVal(a);
                    if (body is null) return Invalid("Missing value for --body.");
                    break;
                case "--readonly":
                    readOnly = true;
                    break;
                case "--timeout":
                    var tv = NextVal(a);
                    if (tv is null || !int.TryParse(tv, out timeout) || timeout < 0)
                        return Invalid("--timeout must be a non-negative integer (0 = wait indefinitely).");
                    break;
                case "--after":
                    var av = NextVal(a);
                    if (av is null || !long.TryParse(av, out var parsedAfter) || parsedAfter < 0)
                        return Invalid("--after must be a non-negative integer.");
                    afterSeq = parsedAfter;
                    break;
                case "--turn":
                    turnId = NextVal(a);
                    if (turnId is null) return Invalid("Missing value for --turn.");
                    break;
                case "--run":
                    runId = NextVal(a);
                    if (runId is null) return Invalid("Missing value for --run.");
                    break;
                case "--card":
                    var cv = NextVal(a);
                    if (cv is null) return Invalid("Missing value for --card.");
                    cards.Add(cv);
                    break;
                case "--button":
                    var bv = NextVal(a);
                    if (bv is null) return Invalid("Missing value for --button.");
                    buttons.Add(bv);
                    break;
                case "--changed":
                    var chv = NextVal(a);
                    if (chv is null) return Invalid("Missing value for --changed.");
                    changed.Add(chv);
                    break;
                case "--partial":
                    partial = true;
                    break;
                case "--duration":
                    var dv = NextVal(a);
                    if (dv is null || !int.TryParse(dv, out var parsedDur) || parsedDur < 100)
                        return Invalid("--duration must be an integer >= 100 (milliseconds).");
                    durationMs = parsedDur;
                    break;
                case "--open":
                    open = true;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    if (a.StartsWith('-')) return Invalid($"Unknown option '{a}'.");
                    if (positional is null) positional = a;
                    else return Invalid($"Unexpected argument '{a}'.");
                    break;
            }
        }

        if (cmd == CliCommand.AgentConnect && url is null && positional is not null)
        {
            url = positional;
            positional = null;
        }
        if (cmd == CliCommand.AgentReply && string.IsNullOrWhiteSpace(positional) && cards.Count == 0)
            return Invalid("beesharp agent reply requires a message text or at least one --card.");
        if (cmd == CliCommand.AgentProgress && string.IsNullOrWhiteSpace(positional))
            return Invalid("beesharp agent progress requires a status message.");
        if (cmd == CliCommand.AgentNavigate && string.IsNullOrWhiteSpace(positional))
            return Invalid("beesharp agent navigate requires a target URL (e.g. /calls).");
        if (cmd == CliCommand.AgentHighlight && string.IsNullOrWhiteSpace(positional))
            return Invalid("beesharp agent highlight requires a target (e.g. bee:42).");

        return new(cmd, Agent: new AgentOptions
        {
            Url = url,
            SessionId = sessionId,
            Token = token,
            ProfilePath = profile,
            Label = label,
            Body = body,
            ReadOnly = readOnly,
            TimeoutSeconds = timeout,
            AfterSeq = afterSeq,
            Positional = positional,
            TurnId = turnId,
            RunId = runId,
            Cards = cards,
            Buttons = buttons,
            Changed = changed,
            Partial = partial,
            DurationMs = durationMs,
            Open = open,
            Json = json,
        });
    }

    private static ParsedArguments Invalid(string msg) => new(CliCommand.Invalid, Error: msg);
}
