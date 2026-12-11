namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

/// <summary>Minimal in-game HUD: map-name toast + touch-friendly menu button.</summary>
internal sealed class Pal5Hud : IDisposable
{
    public const string Menu = "hud_menu";

    private Pal5Hud(URuntimeJsonWidget widget) => Widget = widget;

    public URuntimeJsonWidget Widget { get; }

    public static Pal5Hud? Create()
    {
        // JSON coordinates are design units and the UMG layer applies the
        // viewport DPI scale (0.67 at 720p); compensate so the HUD keeps its
        // intended physical size on both PC and high-DPI devices.
        float s = (float)(1.0 / Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale));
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
                        ["fontSize"] = 22 * s,
                        ["align"] = "left",
                        ["color"] = new JsonArray(0.95, 0.88, 0.68, 1),
                        ["shadowOffset"] = new JsonArray(2, 2),
                        ["shadowColor"] = new JsonArray(0, 0, 0, 0.85f),
                    },
                    new JsonObject
                    {
                        ["type"] = "button",
                        ["id"] = Menu,
                        ["anchor"] = "top_right",
                        ["position"] = new JsonArray(-28 * s, 20 * s),
                        ["size"] = new JsonArray(150 * s, 66 * s),
                        ["text"] = "菜 单",
                        ["fontSize"] = 27 * s,
                        ["align"] = "center",
                        ["color"] = new JsonArray(0.93, 0.90, 0.80, 1),
                        ["normalColor"] = new JsonArray(0.05f, 0.14f, 0.14f, 0.72f),
                        ["hoverColor"] = new JsonArray(0.14f, 0.34f, 0.30f, 0.9f),
                        ["pressedColor"] = new JsonArray(0.22f, 0.48f, 0.40f, 1),
                    },
                },
            },
        };

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 101);
        return widget == null ? null : new Pal5Hud(widget);
    }

    public void ShowMap(string name, float alpha)
    {
        Widget.SetElementText("hud_map", name);
        Widget.SetElementRenderOpacity("hud_map", Math.Clamp(alpha, 0f, 1f));
    }

    public bool ConsumeMenuClick() => Widget.ConsumeClickedButton(out FName id) &&
                                      id.ToString() == Menu;

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
}
