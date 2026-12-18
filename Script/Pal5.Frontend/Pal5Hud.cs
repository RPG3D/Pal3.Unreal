namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.UMG;

/// <summary>Map-name toast, main quest hint and menu button.</summary>
internal sealed class Pal5Hud : IDisposable
{
    public const string Menu = "hud_menu";
    public const string Interact = "hud_interact";
    private string _shownQuest = string.Empty;
    private string? _shownMap;
    private float _shownMapAlpha = -1f;
    public int MapWrites { get; private set; }
    private bool _interactVisible;
    private bool _interactClicked;
    private bool _hudVisible = true;

    private readonly HudArtwork _art;
    private const string Glow = "save_glow";
    private readonly bool _hasGlow;
    public UTexture2D? Logo { get; }

    private Pal5Hud(URuntimeJsonWidget widget, Pal5GameData data, Pal5UvFrame? glow)
    {
        Widget = widget;
        _art = new HudArtwork(widget);
        Logo = _art.BindImage(Menu, "菜单", () => Pal5NativeTexture.Load(data,
            data.UiImagePath(Pal5TitleMenu.LogoAtlas(data)), out _,
            new() { Region = new FVector4(0, 0, 1024, 512) }), 0, 0, 1024, 512);
        widget.SetElementRenderOpacity(Glow + "_art", 0);
        if (glow != null && Logo != null)
        {
            _hasGlow = _art.BindImage(Glow, "", () => Pal5NativeTexture.Load(data,
                data.UiImagePath(glow.Atlas.Replace('\\', '/')), out _,
                new() { Region = new FVector4(glow.U0, glow.V0, glow.U1 - glow.U0, glow.V1 - glow.V0),
                    NormalizedRegion = true, AllowCompressed = true }), 0, 0, 1024, 512) != null;
        }
        _art.BindCursor(Interact, data.Vfs.Resolve("/Mouse/SB_gongji.ani"),
            data.Vfs.Resolve("/Mouse/SB_putong.ani"));
        _art.Show(Interact, false);
    }

    public URuntimeJsonWidget Widget { get; }

    public void PlayAutoSave()
    {
        if (_hasGlow && _hudVisible) Widget.PlayJsonAnimation(new FName("AutoSave"));
    }

    public static Pal5Hud? Create(Pal5GameData data)
    {
        // JSON coordinates are design units and the UMG layer applies the
        // viewport DPI scale (0.67 at 720p); compensate so the HUD keeps its
        // intended physical size on both PC and high-DPI devices.
        float s = (float)(1.0 / Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale));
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
                        ["size"] = new JsonArray(Math.Min(600f, (float)UWidgetLayoutLibrary.ViewportSize.X * 0.46f) * s, 210 * s),
                        ["fontSize"] = 24 * s,
                        ["align"] = "right",
                        ["wrap"] = true,
                        ["text"] = "",
                        ["color"] = new JsonArray(1, 1, 1, 1),
                        ["shadowOffset"] = new JsonArray(2, 2),
                        ["shadowColor"] = new JsonArray(0, 0, 0, 0.95f)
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
            var layer = Pal5ScreenEffect.LogoHighlight(data);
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
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"Logo highlight unavailable: {e.Message}");
        }
        URuntimeJsonWidget? widget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            document.ToJsonString(), 101);
        if (widget == null) return null;
        return new Pal5Hud(widget, data, glow);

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

    public void ShowQuest(string? hint)
    {
        string text = hint ?? string.Empty;
        if (text == _shownQuest) return;
        _shownQuest = text;
        Widget.SetElementText("task_hint", text);
    }

    public void ShowMap(string name, float alpha)
    {
        if (name != _shownMap)
        {
            Widget.SetElementText("hud_map", name);
            _shownMap = name;
            MapWrites++;
        }
        alpha = Math.Clamp(alpha, 0f, 1f);
        if (alpha == _shownMapAlpha) return;
        Widget.SetElementRenderOpacity("hud_map", alpha);
        _shownMapAlpha = alpha;
        MapWrites++;
    }

    public void ShowInteract(bool visible, float deltaTime)
    {
        if (_interactVisible != visible)
        {
            _interactVisible = visible;
            _art.Show(Interact, visible && _hudVisible);
            if (!visible) _interactClicked = false;
        }
        else if (visible && _hudVisible) _art.TickCursor(Interact, deltaTime);
    }

    /// <summary>The retail title screen has no HUD; hide it until gameplay.</summary>
    public void SetVisible(bool visible)
    {
        if (_hudVisible == visible) return;
        _hudVisible = visible;
        Widget.SetElementVisible("hud_map", visible);
        _art.Show(Menu, visible);
        Widget.SetElementVisible("task_hint", visible);
        _art.Show(Interact, visible && _interactVisible);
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

    public void Dispose()
    {
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        _art.Dispose();
    }
}
