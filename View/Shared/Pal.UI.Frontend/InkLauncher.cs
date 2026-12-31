using PalUiFramework;
using System.Text.Json.Nodes;

namespace Pal.UI.Frontend;

/// <summary>Presentation only. Preserve the host's catalog, command IDs and localization keys.</summary>
public static class InkLauncher
{
    public const string Background = "host_background";

    private static readonly Lazy<UiTheme> Night = new(() =>
    {
        using var stream = typeof(InkLauncher).Assembly.GetManifestResourceStream("Pal.UI.Night.json")!;
        using var reader = new StreamReader(stream);
        return UiTheme.Parse(reader.ReadToEnd());
    });

    public static UiTheme NightTheme => Night.Value;

    public static byte[] ReadBackground(Season season = Season.Summer)
    {
        string name = season == Season.Summer ? "Hills" : "Quyuan" + season;
        using var source = typeof(InkLauncher).Assembly.GetManifestResourceStream($"Pal.UI.{name}.png")
            ?? throw new InvalidDataException($"Missing landscape {name}");
        using var bytes = new MemoryStream();
        source.CopyTo(bytes);
        return bytes.ToArray();
    }

    public static string Compose(string catalog)
    {
        var source = UiLayout.Parse(catalog);
        var games = source.Elements.Values
            .Where(n => n.Id.StartsWith(LauncherLayout.GameButtonPrefix, StringComparison.Ordinal)).ToArray();
        // The compact card displays up to six full rows. Larger catalogs retain
        // the host template with its scrollable list.
        if (games.Length is < 1 or > 6) return catalog;
        var layout = JsonNode.Parse(Pal.UI.SharedLayouts.Read("InkLauncher.json"))!.AsObject();
        void Bind(JsonNode node)
        {
            if ((string?)node["id"] is { } id)
            {
                if (source.Elements.TryGetValue(id, out var original))
                {
                    node["text"] = UiJson.GetString(original.Properties, "text", "");
                    node["textKey"] = UiJson.GetString(original.Properties, "textKey", "");
                }
            }
            if (node["children"] is not JsonArray children) return;
            if ((string?)node["bind"] == "games")
            {
                foreach (var game in games)
                {
                    var row = layout["gameItem"]!.DeepClone();
                    row["id"] = game.Id;
                    children.Add(row);
                }
            }
            for (int i = children.Count - 1; i >= 0; i--)
            {
                var child = children[i]!;
                if ((string?)child["id"] == "host_data" && !source.Elements.ContainsKey("host_data"))
                    children.RemoveAt(i);
                else Bind(child);
            }
        }
        Bind(layout["root"]!);
        layout.Remove("gameItem");
        foreach (var key in new[] { "keyActions", "clickQueueSize", "animations" })
            if (source.Source.TryGetProperty(key, out var data)) layout[key] = JsonNode.Parse(data.GetRawText());
        return ApplyTheme(layout);
    }

    internal static string Help() =>
        ApplyTheme(JsonNode.Parse(Pal.UI.SharedLayouts.Read("InstallHelp.json"))!);

    private static string ApplyTheme(JsonNode layout)
    {
        using var stream = typeof(InkLauncher).Assembly.GetManifestResourceStream("Pal.UI.Ink.json")!;
        layout["styles"] = JsonNode.Parse(stream);
        return layout.ToJsonString();
    }
}
