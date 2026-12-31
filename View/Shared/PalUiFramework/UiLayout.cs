using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PalUiFramework;

public enum UiKind { Canvas, Border, Button, Text, RichText, Image, ProgressBar, ScrollBox, Switcher, EditBox }

/// <summary>Logical coordinates have their origin at the top left, with Y increasing downwards.</summary>
public readonly struct UiSlot
{
    public readonly Vector2 Anchor, Position, Size;
    public readonly bool Stretch, Explicit, HasSize;
    public readonly int ZOrder;

    internal UiSlot(JsonElement properties)
    {
        HasSize = properties.TryGetProperty("size", out _);
        Explicit = HasSize || properties.TryGetProperty("anchor", out _) || properties.TryGetProperty("position", out _);
        string name = UiJson.GetString(properties, "anchor", "top_left").ToLowerInvariant();
        Stretch = name == "full";
        Anchor = name switch
        {
            "center" => new(.5f, .5f),
            "top_center" => new(.5f, 0),
            "bottom_center" => new(.5f, 1),
            "bottom_left" => new(0, 1),
            "top_right" => new(1, 0),
            "bottom_right" => new(1, 1),
            _ => Vector2.Zero
        };
        Position = UiJson.Pair(properties, "position", Vector2.Zero);
        Size = UiJson.Pair(properties, "size", new Vector2(200, 48));
        ZOrder = (int)UiJson.GetNumber(properties, "zorder", 0);
    }

    public Vector2 TopLeft(Vector2 parentSize) => Stretch ? Vector2.Zero : (parentSize - Size) * Anchor + Position;
}

public static class UiJson
{
    public static string GetString(JsonElement obj, string name, string fallback) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? fallback : fallback;

    public static float GetNumber(JsonElement obj, string name, float fallback) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetSingle(out var v) ? v : fallback;

    public static bool GetBool(JsonElement obj, string name, bool fallback) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False ? e.GetBoolean() : fallback;

    public static Vector2 Pair(JsonElement obj, string name, Vector2 fallback) =>
        obj.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.Array && e.GetArrayLength() >= 2
            ? new Vector2(e[0].GetSingle(), e[1].GetSingle()) : fallback;

    public static Vector4 Color(JsonElement obj, string name, Vector4 fallback)
    {
        if (!obj.TryGetProperty(name, out var e) || e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 3)
            return fallback;
        return new Vector4(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle(), e.GetArrayLength() >= 4 ? e[3].GetSingle() : 1);
    }
}

public sealed class UiNode
{
    public string Id { get; }
    public UiKind Kind { get; }
    public UiSlot Slot { get; }
    public JsonElement Properties { get; }
    public IReadOnlyList<UiNode> Children { get; }
    internal UiNode? Parent { get; private set; }
    public bool Visible { get; }

    internal UiNode(JsonElement props, Dictionary<string, UiNode> ids, string path, string fallbackId = "")
    {
        if (props.ValueKind != JsonValueKind.Object) throw new JsonException($"Expected an object at {path}.");
        Properties = props;
        Id = UiJson.GetString(props, "id", fallbackId);
        string type = UiJson.GetString(props, "type", "canvas");
        Kind = type.ToLowerInvariant() switch
        {
            "canvas" => UiKind.Canvas, "border" => UiKind.Border, "button" => UiKind.Button,
            "editbox" when Id.Length > 0 => UiKind.EditBox,
            "text" => UiKind.Text, "richtext" => UiKind.RichText, "image" => UiKind.Image,
            "progressbar" => UiKind.ProgressBar, "scrollbox" => UiKind.ScrollBox, "switcher" => UiKind.Switcher,
            _ => throw new JsonException($"Unsupported UI type '{type}' at {path} ({Id}).")
        };
        if (Id.Length != 0 && !ids.TryAdd(Id, this)) throw new JsonException($"Duplicate UI id '{Id}' at {path}.");
        Slot = new UiSlot(props);
        Visible = UiJson.GetBool(props, "visible", true);
        var children = new List<UiNode>();
        if (props.TryGetProperty("child", out var child) && child.ValueKind == JsonValueKind.Object)
            children.Add(new UiNode(child, ids, path + ".child"));
        if (props.TryGetProperty("children", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            int index = 0;
            foreach (var item in list.EnumerateArray())
            {
                children.Add(new UiNode(item, ids, $"{path}.children[{index}]", Kind == UiKind.Switcher ? $"page_{index}" : ""));
                index++;
            }
        }
        // Stable sibling order also determines painting and hit testing on uGUI.
        // Switcher page indices and scroll contents must retain their authored order.
        Children = Kind == UiKind.Canvas && children.Any(child => child.Slot.ZOrder != 0)
            ? children.OrderBy(child => child.Slot.ZOrder).ToArray()
            : children;
        foreach (var item in Children) item.Parent = this;
    }
}

/// <summary>Layout data can outlive the JSON parser. Mutable values and events belong to UiDocument.</summary>
public sealed class UiLayout
{
    public UiNode Root { get; }
    public IReadOnlyDictionary<string, UiNode> Elements { get; }
    public IReadOnlyDictionary<string, string> KeyActions { get; }
    public int ClickQueueSize { get; }
    public JsonElement Source { get; }
    public bool IsResolved { get; }
    private static readonly IReadOnlyDictionary<string, UiListLayout> EmptyLists = new Dictionary<string, UiListLayout>();
    public IReadOnlyDictionary<string, UiListLayout> Lists { get; }
    /// <summary>Bottom-up minimum in design units for a flow page.</summary>
    public Vector2? MinimumSize => Flow?.MinimumSize;
    internal UiFlow? Flow { get; }
    internal IReadOnlyDictionary<string, UiClip> Clips { get; }
    public bool HasAnimation(string name) => Clips.ContainsKey(name);

    public static UiLayout Parse(string json) => Parse(json, null);

    public static UiLayout Parse(string json, Vector2? viewport)
    {
        try { return ParseDocument(json, viewport); }
        // JsonElement uses several exception types for missing fields and wrong value kinds.
        // Give hosts a single format error they can distinguish from renderer failures.
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
        {
            throw new JsonException($"Invalid UI layout: {ex.Message}", ex);
        }
    }

    private static UiLayout ParseDocument(string json, Vector2? viewport)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        bool styled = root.TryGetProperty("styles", out _);
        bool flow = root.TryGetProperty("root", out var body) && UiFlow.IsGroup(UiJson.GetString(body, "type", ""));
        bool composed = root.TryGetProperty("components", out _);
        bool listed = root.TryGetProperty("lists", out _);
        if (!styled && !flow && !composed && !listed) return new UiLayout(root.Clone());

        // Resolve styles before measuring. The serialized tree is also the UMG input.
        var tree = JsonNode.Parse(json)!.AsObject();
        if (composed)
        {
            if (tree["components"] is not JsonObject definitions || tree["root"] is not JsonObject page)
                throw new JsonException("Expected UI components and root objects");
            var expanded = new UiComponents(definitions).Expand(page);
            if (expanded != page) tree["root"] = expanded;
            tree.Remove("components");
            flow = UiFlow.IsGroup((string?)expanded["type"]);
        }
        var lists = listed ? UiListLayout.Expand(tree) : EmptyLists;
        if (styled)
        {
            if (tree["styles"] is not JsonObject styles) throw new JsonException("Expected a styles object.");
            ApplyStyles(tree["root"] ?? tree, styles);
        }
        UiFlow? plan = flow ? new UiFlow(tree, viewport) : null;
        using var resolved = JsonDocument.Parse(tree.ToJsonString());
        return new UiLayout(resolved.RootElement.Clone(), plan, true, lists);
    }

    private static void ApplyStyles(JsonNode node, JsonObject styles)
    {
        if (node is not JsonObject obj) return;
        if (obj["style"] is JsonValue value)
        {
            // Most specific wins: instance, named style, then each ancestor.
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? name = value.GetValue<string>();
            while (name != null)
            {
                if (!seen.Add(name)) throw new JsonException($"Cyclic UI style '{name}'.");
                if (styles[name] is not JsonObject style) throw new JsonException($"Unknown UI style '{name}'.");
                foreach (var field in style)
                {
                    if (field.Key == "extends") continue;
                    if (field.Key is "id" or "child" or "children" or "style")
                        throw new JsonException($"A style cannot supply {field.Key}.");
                    if (!obj.ContainsKey(field.Key)) obj.Add(field.Key, field.Value?.DeepClone());
                }
                name = (string?)style["extends"];
            }
        }
        if (obj["child"] is JsonObject child) ApplyStyles(child, styles);
        if (obj["children"] is JsonArray children)
            foreach (var item in children)
                if (item != null) ApplyStyles(item, styles);
    }

    private UiLayout(JsonElement source, UiFlow? flow = null, bool resolved = false,
        IReadOnlyDictionary<string, UiListLayout>? lists = null)
    {
        Flow = flow;
        Lists = lists ?? EmptyLists;
        IsResolved = resolved;
        Source = source;
        var ids = new Dictionary<string, UiNode>(StringComparer.Ordinal);
        Root = new UiNode(source.TryGetProperty("root", out var root) ? root : source, ids, "root");
        Elements = ids;
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source.TryGetProperty("keyActions", out var actions) && actions.ValueKind == JsonValueKind.Object)
            foreach (var p in actions.EnumerateObject())
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } action)
                    keys[p.Name] = action;
        KeyActions = keys;
        ClickQueueSize = Math.Clamp((int)UiJson.GetNumber(source, "clickQueueSize", 16), 1, 64);
        Clips = UiClip.Parse(source, ids);
    }
}
