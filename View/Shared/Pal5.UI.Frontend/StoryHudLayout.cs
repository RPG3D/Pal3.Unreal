using System.Text.Json.Nodes;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using PalUiFramework;

namespace Pal5.UI.Frontend;

/// <summary>Shared navigation, map toast, objective, interaction artwork and save highlight.</summary>
public static class StoryHudLayout
{
    public const string Menu = "hud_menu";
    public const string Interact = "hud_interact";
    public const string Glow = "save_glow";

    public static void SetFade(UiDocument ui, float alpha, bool white)
    {
        ui.SetOpacity("fade", white ? 0 : alpha);
        ui.SetOpacity("fade_white", white ? alpha : 0);
    }

    public static (string Json, Pal5UvFrame? GlowArt) Build(Pal5GameData data, float pixelWidth, float s, Action<string> warn)
    {
        JsonObject LogoImage(string id) => Image(id, "top_right", -28, 14, 236, 118);
        var document = new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["id"] = "hud_map",
                        ["anchor"] = "top_left",
                        ["position"] = new JsonArray(24 * s, 18 * s),
                        ["size"] = new JsonArray(460 * s, 34 * s),
                        ["text"] = string.Empty,
                        ["fontSize"] = 23 * s,
                        ["align"] = "left",
                        ["color"] = new JsonArray(0.95, 0.88, 0.68, 1),
                        ["shadowOffset"] = new JsonArray(2, 2),
                        ["shadowColor"] = new JsonArray(0, 0, 0, 0.85f),
                    },
                    new JsonObject
                    {
                        ["type"] = "text",
                        ["id"] = "task_hint",
                        ["anchor"] = "top_right",
                        ["position"] = new JsonArray(-28 * s, 146 * s),
                        ["size"] = new JsonArray(Math.Min(600f, pixelWidth * 0.46f) * s, 210 * s),
                        ["fontSize"] = 24 * s,
                        ["align"] = "right",
                        ["wrap"] = true,
                        ["text"] = "",
                        ["color"] = new JsonArray(1, 1, 1, 1),
                        ["shadowOffset"] = new JsonArray(2, 2),
                        ["shadowColor"] = new JsonArray(0, 0, 0, 0.95f)
                    },
                    new JsonObject
                    {
                        ["type"] = "text", ["id"] = "hud_status", ["anchor"] = "top_center",
                        ["position"] = new JsonArray(0, 120 * s), ["size"] = new JsonArray(900 * s, 50 * s),
                        ["fontSize"] = 26 * s, ["align"] = "center", ["text"] = "",
                        ["color"] = new JsonArray(1, .92, .60, 1)
                    },
                    LogoImage(Menu), LogoImage(Glow),
                    HitArea(Menu, "top_right", -18, 8, 256, 130),
                    Image(Interact, "bottom_right", -65, -86, 76, 76),
                    HitArea(Interact, "bottom_right", -28, -80, 150, 88),
                },
            },
        };

        Pal5UvFrame? glow = null;
        try
        {
            var layer = Pal5.UI.Frontend.ScreenEffectLayout.LogoHighlight(data);
            if (layer.Keys.Count >= 2 && layer.Keys[^1].Alpha == 0 &&
                data.UvList.ResolveCard(layer.Sprite) is { } uv)
            {
                var keys = new JsonArray();
                foreach (var k in layer.Keys) keys.Add(new JsonArray(k.Time, k.Alpha));
                document["animations"] = new JsonObject
                {
                    ["AutoSave"] = new JsonObject
                    {
                        ["duration"] = layer.Keys[^1].Time,
                        ["tracks"] = new JsonArray(new JsonObject
                        {
                            ["target"] = Glow + "_art", ["property"] = "RenderOpacity", ["keys"] = keys
                        })
                    }
                };
                glow = uv;
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or FormatException or InvalidOperationException or OverflowException)
        {
            warn($"Logo highlight unavailable: {e.Message}");
        }
        return (document.ToJsonString(), glow);

        JsonObject Image(string id, string anchor, int x, int y, int w, int h) => new()
        {
            ["type"] = "image", ["id"] = id + "_art", ["anchor"] = anchor,
            ["position"] = new JsonArray(x * s, y * s), ["size"] = new JsonArray(w * s, h * s)
        };

        JsonObject HitArea(string id, string anchor, int x, int y, int w, int h) => new()
        {
            ["type"] = "button", ["id"] = id, ["anchor"] = anchor,
            ["position"] = new JsonArray(x * s, y * s), ["size"] = new JsonArray(w * s, h * s),
            ["text"] = "", ["fontSize"] = 28 * s,
            ["normalColor"] = new JsonArray(0, 0, 0, 0),
            ["hoverColor"] = new JsonArray(0, 0, 0, 0),
            ["pressedColor"] = new JsonArray(1, 1, 1, 0.08f)
        };
    }
}
