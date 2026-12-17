namespace Beesharp.Client.Traces;

internal static class TraceLink
{
    public static string Href(string id, int? n, string? branch, string? span = null) =>
        $"traces?run={Uri.EscapeDataString(id)}" + (n.HasValue ? $"&bee={n}" : "") +
        (string.IsNullOrEmpty(branch) ? "" : $"&branch={Uri.EscapeDataString(branch)}") +
        (span is null ? "" : $"&span={Uri.EscapeDataString(span)}");
}
