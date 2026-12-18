using System.Globalization;
using System.Web;

namespace Beesharp.Client.Runs;

/// <summary>Translate shareable run paths to the existing pages and their one-based filters.</summary>
public static class RunLink
{
    private static bool Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0;
    private static bool TraceId(string s) => s.Length == 32 && s.All(Uri.IsHexDigit);
    public static bool ValidId(string id) => !string.IsNullOrWhiteSpace(id) && id is not ("." or "..") && id.IndexOfAny(['/', '\\', '?', '#']) < 0;

    public static string? Resolve(string id, string? path, string query)
    {
        if (!ValidId(id)) return null;
        var parts = (path ?? "").Trim('/').Split('/');
        var page = parts switch
        {
            [""] => "overview",
            ["calls" or "logs" or "environment" or "traces"] => parts[0],
            ["scenario", var n] when Number(n) => $"scenario/{n}",
            ["scenario", var n, "bee", var b] when Number(n) && Number(b) => $"scenario/{n}",
            ["traces", var t] when TraceId(t) => "traces",
            _ => null
        };
        if (page == null) return null;
        var args = HttpUtility.ParseQueryString(query);
        args["run"] = id;
        if (parts.Length == 4) args["bee"] = parts[3];
        if (parts is ["traces", var trace])
        {
            args.Remove("bee");
            args["traceId"] = trace;
        }
        return page + "?" + args;
    }

    public static string? Share(string currentId, string relative)
    {
        var url = relative.Split('#')[0].Split('?', 2);
        var page = url[0].Trim('/');
        var args = HttpUtility.ParseQueryString(url.Length == 2 ? url[1] : "");
        var id = args["run"] ?? currentId;
        if (!ValidId(id)) return null;
        args.Remove("run");
        var root = "runs/" + Uri.EscapeDataString(id);
        var target = page.Split('/') switch
        {
            ["overview"] => root,
            ["calls" or "logs" or "environment" or "traces"] => root + "/" + page,
            ["scenario", var n] when Number(n) => root + "/" + page,
            _ => null
        };
        if (target == null) return null;
        if (page.StartsWith("scenario/", StringComparison.Ordinal) && args["bee"] is { } bee && Number(bee))
        {
            target += "/bee/" + bee;
            args.Remove("bee");
        }
        if (page == "traces" && args["traceId"] is { } trace && TraceId(trace))
        {
            target += "/" + trace;
            args.Remove("traceId");
            args.Remove("bee");
        }
        return args.Count == 0 ? target : target + "?" + args;
    }
}
