using System.Text.Json;
using System.Text.Json.Nodes;

namespace PalUiFramework;

/// <summary>Expand page-local templates before applying styles and measuring.
/// Slots are caller-owned subtrees. Component internals may use a per-instance prefix.</summary>
internal sealed class UiComponents(JsonObject definitions)
{
    private readonly HashSet<string> _expanding = new(StringComparer.Ordinal);

    internal JsonObject Expand(JsonObject node, string prefix = "")
    {
        if (node["slot"] != null) throw new JsonException("Unbound UI component slot");
        if (node["component"] is { } key)
        {
            string name = key.GetValue<string>();
            if (definitions[name] is not JsonObject template) throw new JsonException($"Unknown UI component '{name}'");
            if (!_expanding.Add(name)) throw new JsonException($"Cyclic UI component '{name}'");
            string scope = prefix + ((string?)node["prefix"] ?? "");
            var slots = node["slots"]?.AsObject() ?? new JsonObject();
            var used = new HashSet<string>(StringComparer.Ordinal);
            var instance = template.DeepClone().AsObject();
            foreach (var field in node)
            {
                if (field.Key is "component" or "slots" or "prefix") continue;
                if (field.Key is "type" or "children" or "child")
                    throw new JsonException($"Use named slots to change the structure of '{name}'");
                instance[field.Key] = field.Value?.DeepClone();
            }

            JsonObject Fill(JsonObject part)
            {
                if (part["slot"] is { } target)
                {
                    string id = target.GetValue<string>();
                    if (slots[id] is not JsonObject content || !used.Add(id))
                        throw new JsonException($"Missing or repeated slot '{id}' in '{name}'");
                    return content.DeepClone().AsObject();
                }
                VisitChildren(part, Fill);
                return part;
            }

            var result = Expand(Fill(instance), scope);
            if (used.Count != slots.Count) throw new JsonException($"Unused slot supplied to '{name}'");
            _expanding.Remove(name);
            return result;
        }

        if (prefix.Length != 0 && node["id"] is { } local) node["id"] = prefix + local.GetValue<string>();
        VisitChildren(node, child => Expand(child, prefix));
        return node;
    }

    private static void VisitChildren(JsonObject node, Func<JsonObject, JsonObject> visit)
    {
        if (node["child"] is JsonObject child)
        {
            var result = visit(child);
            if (result != child) node["child"] = result;
        }
        if (node["children"] is not JsonArray list) return;
        for (int i = 0; i < list.Count; i++)
        {
            var item = list[i] as JsonObject ?? throw new JsonException("Expected a component child");
            var result = visit(item);
            if (result != item) list[i] = result;
        }
    }
}
