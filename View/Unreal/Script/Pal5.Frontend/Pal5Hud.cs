using Pal5.UI.Frontend;
namespace ManagedPalUnreal;

using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.UMG;

/// <summary>Map-name toast, main quest hint and menu button.</summary>
internal sealed class Pal5Hud : IDisposable
{
    public const string Menu = StoryHudLayout.Menu;
    public const string Interact = StoryHudLayout.Interact;
    private string _shownQuest = string.Empty;
    private string? _shownMap;
    private float _shownMapAlpha = -1f;
    public int MapWrites { get; private set; }
    private bool _interactVisible;
    private bool _interactClicked;
    private bool _hudVisible = true;

    private readonly HudArtwork _art;
    private const string Glow = StoryHudLayout.Glow;
    private readonly bool _hasGlow;
    public UTexture2D? Logo { get; }

    private Pal5Hud(PalWidget widget, Pal5GameData data, Pal5UvFrame? glow)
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

    public PalWidget Widget { get; }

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
        var layout = StoryHudLayout.Build(data, (float)UWidgetLayoutLibrary.ViewportSize.X, s,
            message => UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", message));
        var widget = PalWidget.CreateJsonWidget(layout.Json, 101);
        return widget == null ? null : new Pal5Hud(widget, data, layout.GlowArt);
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
        PalWidget.RemoveJsonWidget(Widget);
        _art.Dispose();
    }
}
