using System.Text.Json.Nodes;
using GameHost.Contracts;

namespace GameHost;

internal static class GameLauncherLayout
{
    public const string GameButtonPrefix = "host_game:";

    // The JSON owns geometry and styling; C# only repeats its row template for
    // catalog data. Every game shares one continuous list, without page state.
    public static string BindGames(string json, IReadOnlyList<GameDescriptor> games)
    {
        JsonNode document = JsonNode.Parse(json) ?? throw new InvalidDataException("Empty game-list layout.");
        JsonNode template = document["gameItemTemplate"]
            ?? throw new InvalidDataException("Game-list layout has no item template.");
        double x = template["position"]![0]!.GetValue<double>();
        double y = template["position"]![1]!.GetValue<double>();
        double itemWidth = template["size"]![0]!.GetValue<double>();
        double itemHeight = template["size"]![1]!.GetValue<double>();
        double gap = document["gameItemGap"]!.GetValue<double>();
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
        foreach (GameDescriptor game in games)
        {
            bool wide = fullRows.Contains(game.Id);
            if (wide && column != 0)
            {
                row++;
                column = 0;
            }

            JsonNode rowNode = template.DeepClone();
            rowNode["id"] = GameButtonPrefix + game.Id;
            rowNode["text"] = game.Title;
            rowNode["textKey"] = "host.game." + game.Id;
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
