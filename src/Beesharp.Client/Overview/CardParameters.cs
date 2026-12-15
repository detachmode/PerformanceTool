using Beesharp.Client.Editor.Parameters;
using System.Text.Json;
using System.Text.Json.Nodes;
using Beesharp.Services.Scenarios.Spec;

namespace Beesharp.Client.Overview;

public sealed class CardParameters
{
    public List<SummaryLine> Lines { get; } = [];
    public int Hidden { get; private set; }

    public CardParameters(ParameterSpec? spec, JsonObject values, bool inspect)
    {
        Add(spec, values, inspect, false, 0);
    }

    private void Add(ParameterSpec? spec, JsonObject? values, bool inspect, bool hidden, int depth)
    {
        var fields = spec?.Fields ?? [];
        var groups = fields.Where(f => !string.IsNullOrWhiteSpace(f.GroupName)).ToLookup(f => f.GroupName!);
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.GroupName))
                AddField(field, depth);
            else if (groups[field.GroupName].First() == field)
            {
                var start = Lines.Count;
                foreach (var member in groups[field.GroupName]) AddField(member, depth + 1);
                if (Lines.Count > start) Lines.Insert(start, new(field.GroupName, "", depth, Heading: true));
            }
        }

        if (inspect && values is not null)
            foreach (var (key, value) in values)
                if (!fields.Any(f => string.Equals(f.JsonName, key, StringComparison.OrdinalIgnoreCase)))
                    Lines.Add(new(key, Format(FieldKind.Text, value), depth));

        void AddField(FieldSpec field, int level)
        {
            var omit = hidden || (!inspect && (field.Advanced || field.HideOnCard));
            var label = inspect ? field.JsonName : field.Label;
            var node = values?[field.JsonName];
            if (field.Children is { } children)
            {
                var start = Lines.Count;
                Add(children, node as JsonObject, inspect, omit, level + 1);
                if (Lines.Count > start) Lines.Insert(start, new(label, "", level, Heading: true));
            }
            else if (omit) Hidden++;
            else Lines.Add(new(label, Format(field.Kind, node), level));
        }
    }

    private static string Format(FieldKind kind, JsonNode? node)
    {
        if (node is null) return "—";
        if (node is JsonArray arr) return $"{arr.Count} {(arr.Count == 1 ? "item" : "items")}";
        if (node is JsonObject obj) return $"{obj.Count} {(obj.Count == 1 ? "key" : "keys")}";
        if (node is JsonValue v)
        {
            if (v.GetValueKind() == JsonValueKind.True) return "true";
            if (v.GetValueKind() == JsonValueKind.False) return "false";
            if (v.GetValueKind() == JsonValueKind.Number) return v.ToJsonString();
            if (v.TryGetValue<string>(out var s))
            {
                if (kind == FieldKind.Duration && DurationFormat.TryParse(s, out var duration)) return DurationUnit.Display(duration);
                if (kind == FieldKind.Secret) return s.Length > 0 ? "••••" : "—";
                return string.IsNullOrEmpty(s) ? "—" : s;
            }
        }
        return node.ToJsonString();
    }
}
