using System.Text.Json.Nodes;

namespace Pal.UI.Frontend;

/// <summary>Dynamic pages use the same wire format as embedded layouts. No reflection-based serialization on AOT.</summary>
public static class MenuLayouts
{
    private static JsonObject Text(string id, string text, int x, int y, int width, int height, int size, string key = "") => new()
    {
        ["type"] = "text", ["id"] = id, ["text"] = text, ["textKey"] = key,
        ["fontSize"] = size, ["align"] = "left", ["wrap"] = true,
        ["color"] = new JsonArray(.96, .89, .74, 1), ["position"] = new JsonArray(x, y), ["size"] = new JsonArray(width, height)
    };

    private static JsonObject Button(string id, string text, int x, int y, int width, int height = 59, string key = "", bool wrap = false) => new()
    {
        ["type"] = "button", ["id"] = id, ["text"] = text, ["textKey"] = key,
        ["fontSize"] = 25, ["wrap"] = wrap, ["position"] = new JsonArray(x, y), ["size"] = new JsonArray(width, height),
        ["normalColor"] = new JsonArray(.11, .22, .29, 1)
    };

    private static JsonObject Canvas(JsonArray children) => new() { ["type"] = "canvas", ["children"] = children };

    private static string Panel(int width, int height, JsonArray children, JsonObject keys, bool dim = false)
    {
        var root = new JsonArray();
        if (dim) root.Add(new JsonObject { ["type"] = "border", ["anchor"] = "full", ["color"] = new JsonArray(0, 0, 0, .55) });
        root.Add(new JsonObject
        {
            ["type"] = "border", ["anchor"] = "center", ["size"] = new JsonArray(width, height),
            ["color"] = new JsonArray(.035, .055, .075, .98), ["child"] = Canvas(children)
        });
        return new JsonObject { ["root"] = Canvas(root), ["keyActions"] = keys }.ToJsonString();
    }

    private static JsonObject Back(string action) => new() { ["Escape"] = action, ["Tab"] = action };

    public const string StatsId = "perf_stats";

    public static string GamePause(double width, double height, bool stats = true) =>
        SharedLayouts.FitPause(PauseTemplate(width, height, stats), width, height);

    private static string PauseTemplate(double width, double height, bool stats)
    {
        string json = SharedLayouts.TranslateCegui(SharedLayouts.Read("GameMenu.xml"),
            SharedLayouts.Read("GameMenuTheme.json"), width, height);
        if (!stats) return json;
        var root = JsonNode.Parse(json)!;
        var panel = PausePanel(root);
        panel["size"] = new JsonArray(1168, 597);
        panel["child"]!["children"]!.AsArray().Add(new JsonObject
        {
            ["type"] = "button", ["id"] = StatsId, ["text"] = "性能统计 · 关", ["fontSize"] = 33,
            ["align"] = "center", ["position"] = new JsonArray(34, 482), ["size"] = new JsonArray(1100, 78),
            ["color"] = new JsonArray(.86,.9,.84,1), ["normalColor"] = new JsonArray(.07,.13,.14,1),
            ["hoverColor"] = new JsonArray(.12,.21,.21,1), ["pressedColor"] = new JsonArray(.052,.095,.1,1)
        });
        return root.ToJsonString();
    }

    private static JsonNode PausePanel(JsonNode root) => root["root"]!["children"]![0]!["children"]!.AsArray()
        .Single(node => (string?)node?["id"] == "pal4_menu_panel")!;

    // PAL3 retains the action IDs used by its scripts and automation. Its two
    // extra commands share the last row of the same pause panel as PAL4/5.
    public static string Pause(string title, bool autoAdvance, bool fromTitle, string stats, bool sceneMenu = true,
        double width = 1920, double height = 1080)
    {
        var root = JsonNode.Parse(PauseTemplate(width, height, true))!;
        var items = PausePanel(root)["child"]!["children"]!.AsArray();
        JsonNode Bind(string source, string target, string label)
        {
            var entry = items.Single(node => (string?)node?["id"] == source)!;
            entry["id"] = target;
            entry["text"] = label;
            entry.AsObject().Remove("textKey");
            return entry;
        }
        Bind("pal4_menu_heading","menu_heading",title);
        Bind("pal4_menu_resume","resume",fromTitle ? "返回" : "继续游戏");
        Bind("pal4_menu_auto","auto",autoAdvance ? "自动对话 · 开" : "自动对话 · 关");
        Bind("pal4_menu_diagnostics","scene","切换场景")["visible"] = sceneMenu;
        Bind("pal4_menu_saves","saves","存档与读档");
        Bind("pal4_menu_story","story","剧情点");
        Bind("pal4_menu_audio","presentation","表现设置");
        Bind("pal4_menu_maze","exit_host","返回游戏列表");
        Bind("pal4_menu_mainmenu","mainmenu","返回标题");
        var perf = Bind(StatsId,"stats",stats);
        perf["size"] = new JsonArray(540, 78);
        var quit = perf.DeepClone();
        quit["position"] = new JsonArray(594,482);
        quit["id"] = "quit";
        quit["text"] = "退出游戏";
        items.Add(quit);
        root["keyActions"] = Back("resume");
        return SharedLayouts.FitPause(root.ToJsonString(), width, height);
    }

    public static string Story() => SharedLayouts.Read("StoryMenu.json");

    // Extend the navigation row before PalUI resolves components and styles.
    // The host can mount a native text editor in the optional search slot.
    public static string StoryWithMaps(bool search = false)
    {
        var layout = JsonNode.Parse(Story())!.AsObject();
        var actions = FindActions(layout["root"])
            ?? throw new InvalidDataException("StoryMenu is missing its navigation row");
        actions.Add(new JsonObject { ["style"] = "navigation", ["id"] = "story_maps", ["text"] = "全部地图" });
        if (search)
        {
            layout["styles"]!["navigation"]!["minSize"] = new JsonArray(136, 57);
            actions.Add(new JsonObject
            {
                ["type"] = "border", ["id"] = "story_filter", ["minSize"] = new JsonArray(240, 54),
                ["color"] = new JsonArray(0, 0, 0, 0)
            });
        }
        return layout.ToJsonString();

        static JsonArray? FindActions(JsonNode? node)
        {
            if (node is JsonObject obj)
            {
                if ((string?)obj["id"] == "story_prev") return obj.Parent as JsonArray;
                foreach (var field in obj)
                    if (FindActions(field.Value) is { } actions) return actions;
            }
            else if (node is JsonArray children)
            {
                foreach (var child in children)
                    if (FindActions(child) is { } actions) return actions;
            }
            return null;
        }
    }

    public static string Pal3Saves(int manualSlots, double width = 1920, double height = 1080)
    {
        var layout = JsonNode.Parse(SharedLayouts.BuildSaveMenu(width, height, manualSlots))!;
        var controls = layout["root"]!["children"]![0]!["child"]!["children"]!.AsArray();
        var original = controls.Single(item => (string?)item?["id"] == "saves_original");
        controls.Remove(original);
        layout["keyActions"] = new JsonObject { ["Tab"] = "menu_tab", ["Escape"] = "menu_escape" };
        return layout.ToJsonString();
    }

    public static string Travel(string title, IReadOnlyList<(string Id, string Label)> destinations,
        string backId, string backLabel, string emptyText, JsonObject? keyActions = null)
    {
        var rows = new JsonArray();
        for (int i = 0; i < destinations.Count; ++i)
            rows.Add(Button(destinations[i].Id, destinations[i].Label, i % 4 * 218, i / 4 * 66, 210, 58, wrap: true));
        var items = new JsonArray(
            Text("title", title, 28, 20, 880, 52, 36),
            new JsonObject { ["type"] = "scrollbox", ["id"] = "travel_slots", ["position"] = new JsonArray(28, 86),
                ["size"] = new JsonArray(880, 452), ["child"] = Canvas(rows) },
            Text("menu_status", destinations.Count == 0 ? emptyText : "", 28, 576, 700, 48, 24),
            Button(backId, backLabel, 754, 566, 154, 58, wrap: true));
        return Panel(974, 682, items, keyActions ?? new JsonObject { ["Escape"] = "close", ["M"] = "close" });
    }

    public const int OriginalRows = 8;
    public static string OriginalSaves(int page, int pages, IReadOnlyList<string> rows, string message)
    {
        var items = new JsonArray(
            Text("title", "原版存档（旧的回忆）", 32, 20, 960, 46, 34),
            Button("orig_prev", "上一页", 42, 84, 190, 46),
            Text("orig_page", $"{page + 1}/{pages}", 478, 86, 175, 46, 26),
            Button("orig_next", "下一页", 788, 84, 190, 46));
        for (int i = 0; i < rows.Count; ++i)
        {
            var button = Button($"orig_{i}", rows[i], 42, 145 + i * 62, 936, 56);
            button["align"] = "left";
            items.Add(button);
        }
        if (rows.Count == 0) items.Add(Text("empty", "没有找到存档", 42, 200, 920, 56, 26));
        items.Add(Button("back", "返 回", 400, 656, 220, 55));
        items.Add(Text("menu_status", message, 42, 728, 936, 46, 24));
        return Panel(1020, 790, items, Back("back"), true);
    }
}
