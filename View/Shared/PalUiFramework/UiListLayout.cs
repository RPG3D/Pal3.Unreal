using System.Text.Json;
using System.Text.Json.Nodes;

namespace PalUiFramework;

/// <summary>One fixed-height button template. Widget IDs identify reusable
/// controls, never save numbers, inventory IDs or indices in the model.</summary>
public sealed class UiListLayout
{
    public string Id { get; }
    public string ContentId { get; }
    public string EndId { get; }
    public float Height { get; }
    public float Stride { get; }
    public float RowHeight { get; }
    public int Overscan { get; }
    public IReadOnlyList<string> Rows { get; }

    private UiListLayout(string id, JsonObject scroll, JsonObject description)
    {
        Id = id;
        ContentId = id + "__content";
        EndId = id + "__end";
        if ((string?)scroll["type"] != "scrollbox" || scroll.ContainsKey("child") || scroll.ContainsKey("children") ||
            scroll["size"] is not JsonArray { Count: 2 } size ||
            description["row"] is not JsonObject row || (string?)row["type"] != "button" ||
            row["size"] is not JsonArray { Count: 2 } rowSize || row.ContainsKey("children") || row.ContainsKey("child"))
            throw new JsonException($"List '{id}' requires an empty scrollbox and a fixed-size button");

        float width = size[0]?.GetValue<float>() ?? 0;
        float rowWidth = rowSize[0]?.GetValue<float>() ?? 0;
        if (!(width > 0 && rowWidth > 0 && rowWidth <= width && float.IsFinite(width)))
            throw new JsonException($"List '{id}' needs a positive row width within its viewport");
        Height = size[1]?.GetValue<float>() ?? 0;
        RowHeight = rowSize[1]?.GetValue<float>() ?? 0;
        Stride = description["stride"]?.GetValue<float>() ?? RowHeight;
        Overscan = description["overscan"]?.GetValue<int>() ?? 1;
        if (!(Height > 0 && RowHeight > 0 && Stride >= RowHeight) ||
            !float.IsFinite(Height) || !float.IsFinite(Stride) || Overscan < 0)
            throw new JsonException($"Invalid list dimensions for '{id}'");
        // Include the partial row at the far edge, plus a buffer on either side.
        int capacity = checked((int)Math.Ceiling(Height / Stride) + 1 + 2 * Overscan);
        var controls = new JsonArray();
        var names = new string[capacity];
        for (int i = 0; i < capacity; ++i)
        {
            var button = row.DeepClone();
            names[i] = id + "__row_" + i;
            button["id"] = names[i];
            button["position"] = new JsonArray(0, 0);
            button["visible"] = false;
            controls.Add(button);
        }
        Rows = names;
        // UMG measures canvas contents from the furthest non-collapsed child.
        controls.Add(new JsonObject { ["type"] = "border", ["id"] = EndId,
            ["size"] = new JsonArray(1, 1), ["color"] = new JsonArray(0, 0, 0, 0) });
        scroll["child"] = new JsonObject { ["type"] = "canvas", ["id"] = ContentId,
            ["size"] = size.DeepClone(), ["children"] = controls };
    }

    internal static IReadOnlyDictionary<string, UiListLayout> Expand(JsonObject page)
    {
        var definitions = page["lists"] as JsonObject ?? throw new JsonException("Expected lists object");
        var result = new Dictionary<string, UiListLayout>(StringComparer.Ordinal);
        void Visit(JsonObject node)
        {
            if ((string?)node["id"] is { Length: > 0 } id && definitions[id] is JsonObject definition)
            {
                result.Add(id, new UiListLayout(id, node, definition));
                return;
            }
            if (node["child"] is JsonObject child) Visit(child);
            if (node["children"] is JsonArray children)
                foreach (var item in children.OfType<JsonObject>()) Visit(item);
        }
        Visit(page["root"] as JsonObject ?? throw new JsonException("A list needs a root"));
        if (result.Count != definitions.Count) throw new JsonException("List target not found");
        page.Remove("lists");
        return result;
    }
}

public interface IUiListBackend
{
    void SetListExtent(UiListLayout list, int count, float height);
    void SetListOffset(UiListLayout list, float offset);
    void BindListRow(UiListLayout list, string row, int index, float top, string action);
}
