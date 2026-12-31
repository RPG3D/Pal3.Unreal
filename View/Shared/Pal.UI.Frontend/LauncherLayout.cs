using System.Text.Json.Nodes;

namespace Pal.UI.Frontend;

public static class LauncherLayout
{
    public const string GameButtonPrefix = "host_game:";

    // The JSON owns geometry and styling; C# only repeats its row template for
    // catalog data. Every game shares one continuous list, without page state.
    public static string BindGames<T>(string json, IReadOnlyList<T> games, Func<T, string> idOf, Func<T, string> titleOf, bool showDataFolder = false)
    {
        JsonNode document = JsonNode.Parse(json) ?? throw new InvalidDataException("Empty game-list layout.");
        JsonNode template = document["gameItemTemplate"]
            ?? throw new InvalidDataException("Game-list layout has no item template.");
        double x = template["position"]![0]!.GetValue<double>();
        double y = template["position"]![1]!.GetValue<double>();
        double itemWidth = template["size"]![0]!.GetValue<double>();
        double itemHeight = template["size"]![1]!.GetValue<double>();
        double gap = document["gameItemGap"]?.GetValue<double>() ?? 12;
        int columns = Math.Max(1, document["columns"]?.GetValue<int>() ?? 1);
        var fullRows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (document["fullRowGames"] is JsonArray fullRowNodes)
            foreach (JsonNode? item in fullRowNodes)
                if (item?.GetValue<string>() is string id) fullRows.Add(id);

        JsonNode list = Find(document["root"]!, "host_game_rows")
            ?? throw new InvalidDataException("Game-list layout has no row container.");
        var rows = new JsonArray();
        int row = 0;
        int column = 0;
        double fullWidth = columns * itemWidth + (columns - 1) * gap;
        foreach (T game in games)
        {
            string gameId = idOf(game);
            bool wide = fullRows.Contains(gameId);
            if (wide && column != 0)
            {
                row++;
                column = 0;
            }

            JsonNode rowNode = template.DeepClone();
            rowNode["id"] = GameButtonPrefix + gameId;
            rowNode["text"] = titleOf(game);
            rowNode["textKey"] = "host.game." + gameId;
            rowNode["position"] = new JsonArray(
                wide ? x : x + column * (itemWidth + gap),
                y + row * (itemHeight + gap));
            rowNode["size"] = new JsonArray(wide ? fullWidth : itemWidth, itemHeight);
            rows.Add(rowNode);

            if (wide)
            {
                row++;
                column = 0;
            }
            else
            {
                column++;
                if (column >= columns)
                {
                    row++;
                    column = 0;
                }
            }
        }

        // Each host owns its catalog and branding. The set of launcher actions
        // is defined once for both skins, including the iOS-only folder picker.
        if (Find(document["root"]!, "host_actions") is { } bar)
        {
            var actions = JsonNode.Parse(SharedLayouts.Read("LauncherActions.json"))!["children"]!.AsArray();
            var controls = new JsonArray();
            foreach (var action in actions)
                if (showDataFolder || action!["id"]!.GetValue<string>() != "host_data")
                    controls.Add(action!.DeepClone());
            bar["children"] = controls;
        }
        list["children"] = rows;
        return document.ToJsonString();
    }

    private static JsonNode? Find(JsonNode node, string id)
    {
        if (node["id"]?.GetValue<string>() == id) return node;
        if (node["child"] is { } child && Find(child, id) is { } found) return found;
        if (node["children"] is JsonArray children)
            foreach (JsonNode? item in children)
                if (item != null && Find(item, id) is { } match) return match;
        return null;
    }
}
