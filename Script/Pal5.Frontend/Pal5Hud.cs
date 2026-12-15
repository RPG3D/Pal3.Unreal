namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

/// <summary>Map-name toast, main quest hint and menu button.</summary>
internal sealed class Pal5Hud : IDisposable
{
    public const string Menu = "hud_menu";
    public const string Interact = "hud_interact";
    private string _shownQuest = string.Empty;
    private bool _interactVisible;
    private bool _interactClicked;
    private bool _hudVisible = true;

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
                        ["type"] = "text",
                        ["id"] = "task_hint",
                        ["anchor"] = "top_right",
                        ["position"] = new JsonArray(-28 * s, 104 * s),
                        ["size"] = new JsonArray(Math.Min(600f, (float)UWidgetLayoutLibrary.ViewportSize.X * 0.46f) * s, 210 * s),
                        ["fontSize"] = 23 * s,
                        ["align"] = "right",
                        ["wrap"] = true,
                        ["text"] = "",
                        ["color"] = new JsonArray(1, 1, 1, 1),
                        ["shadowOffset"] = new JsonArray(2, 2),
                        ["shadowColor"] = new JsonArray(0, 0, 0, 0.95f)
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
                    new JsonObject
                    {
                        ["type"] = "button",
                        ["id"] = Interact,
                        ["anchor"] = "bottom_right",
                        ["position"] = new JsonArray(-28 * s, -92 * s),
                        ["size"] = new JsonArray(150 * s, 66 * s),
                        ["text"] = "交 互",
                        ["fontSize"] = 27 * s,
                        ["align"] = "center",
                        ["color"] = new JsonArray(0.93, 0.90, 0.80, 1),
                        ["normalColor"] = new JsonArray(0.20f, 0.16f, 0.06f, 0.78f),
                        ["hoverColor"] = new JsonArray(0.42f, 0.34f, 0.14f, 0.94f),
                        ["pressedColor"] = new JsonArray(0.62f, 0.50f, 0.22f, 1),
                    },
                },
            },
        };

        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 101);
        if (widget == null) return null;
        widget.SetElementVisible(Interact, false);
        return new Pal5Hud(widget);
    }

    public void ShowQuest(string? hint)
    {
        string text = hint ?? string.Empty;
        if (text == _shownQuest) return;
        _shownQuest = text;
        Widget.SetElementText("task_hint", text);
    }

    public void ShowMap(string name, float alpha)
    {
        Widget.SetElementText("hud_map", name);
        Widget.SetElementRenderOpacity("hud_map", Math.Clamp(alpha, 0f, 1f));
    }

    public void ShowInteract(bool visible)
    {
        if (_interactVisible != visible)
        {
            _interactVisible = visible;
            Widget.SetElementVisible(Interact, visible && _hudVisible);
            if (!visible) _interactClicked = false;
        }
    }

    /// <summary>The retail title screen has no HUD; hide it until gameplay.</summary>
    public void SetVisible(bool visible)
    {
        _hudVisible = visible;
        Widget.SetElementVisible("hud_map", visible);
        Widget.SetElementVisible(Menu, visible);
        Widget.SetElementVisible("task_hint", visible);
        Widget.SetElementVisible(Interact, visible && _interactVisible);
    }

    public bool ConsumeMenuClick()
    {
        bool menu = false;
        while (Widget.ConsumeClickedButton(out FName id))
        {
            string clicked = id.ToString();
            if (string.Equals(clicked, Menu, StringComparison.OrdinalIgnoreCase)) menu = true;
            else if (string.Equals(clicked, Interact, StringComparison.OrdinalIgnoreCase) && _interactVisible)
                _interactClicked = true;
        }
        return menu;
    }

    public bool ConsumeInteractClick()
    {
        if (!_interactClicked) return false;
        _interactClicked = false;
        return true;
    }

    public void Dispose() => URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
}
