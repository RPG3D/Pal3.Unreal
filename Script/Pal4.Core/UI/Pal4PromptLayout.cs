using System.Linq;
namespace Pal4.Core.UI;

using System;
using System.Numerics;
using System.Text.Json.Nodes;

/// <summary>Fits the static JSON prompt without render-scaling its glyphs.</summary>
public static class Pal4PromptLayout
{
    public const int RowsPerPage = 4;

    public static string Fit(string template, double width, double height, Vector2 position)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "A prompt needs a valid viewport.");
        JsonNode document = JsonNode.Parse(template) ?? throw new ArgumentException("Empty prompt layout.");
        var panel = document["root"]!["children"]!.AsArray().Single(item => (string?)item?["id"] == "prompt_panel")!;
        double panelWidth = (double)panel["size"]![0]!, panelHeight = (double)panel["size"]![1]!;
        double scale = Math.Clamp(Math.Min((width - 48) / panelWidth, (height - 32) / panelHeight), 0.1, 1);
        void Visit(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                foreach (string key in new[] { "position", "size" })
                    if (obj[key] is JsonArray array && array.Count == 2)
                        for (int i = 0; i < 2; i++) array[i] = array[i]!.GetValue<double>() * scale;
                if (obj["fontSize"] != null)
                    obj["fontSize"] = Math.Max(12, (int)Math.Round(obj["fontSize"]!.GetValue<double>() * scale));
                if (obj["scrollbarThickness"] != null)
                    obj["scrollbarThickness"] = obj["scrollbarThickness"]!.GetValue<double>() * scale;
                foreach (var pair in obj) Visit(pair.Value);
                if (obj["id"]?.GetValue<string>() == "prompt_panel")
                {
                    float x = float.IsFinite(position.X) && position.X is >= 0 and <= 1 ? position.X : 0.5f;
                    float y = float.IsFinite(position.Y) && position.Y is >= 0 and <= 1 ? position.Y : 0.5f;
                    obj["position"] = new JsonArray((x - 0.5) * Math.Max(0, width - 48 - panelWidth * scale),
                        (y - 0.5) * Math.Max(0, height - 32 - panelHeight * scale));
                }
            }
            else if (node is JsonArray array)
                foreach (var child in array) Visit(child);
        }
        Visit(document);
        return document.ToJsonString();
    }
}
