namespace ManagedPalUnreal;

using Pal5.UI.Frontend;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.Core;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.PalUnreal;
using UnrealSharp.UMG;


/// <summary>Retail title layout with a separate hit area for each idle badge.</summary>
internal sealed class Pal5TitleMenu : IDisposable
{
    public const string NewGame = TitleLayout.NewGame;
    public const string LoadGame = TitleLayout.LoadGame;
    public const string Gallery = TitleLayout.Gallery;
    public const string History = TitleLayout.History;
    public const string Dlc = TitleLayout.Dlc;
    public const string Music = TitleLayout.Music;
    public const string About = TitleLayout.About;
    public const string Quit = TitleLayout.Quit;

    private readonly List<UTexture2D> _owned;
    private Pal5ScreenEffect? _intro;

    private Pal5TitleMenu(PalWidget widget, List<UTexture2D> owned)
    {
        Widget = widget;
        _owned = owned;
    }

    public PalWidget Widget { get; }

    internal static string LogoAtlas(Pal5GameData data) => TitleLayout.LogoAtlas(data);

    public static Pal5TitleMenu? Create(Pal5GameData data, UTexture2D? hudLogo)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double dpi = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float w = (float)(viewport.X / dpi), h = (float)(viewport.Y / dpi);
        var owned = new List<UTexture2D>();
        var placed = new List<(string Id, UTexture2D Texture, float Alpha)>();
        var layout = TitleLayout.Build(data, w, h,
            (atlas, x, y, width, height) => atlas == LogoAtlas(data) && hudLogo != null
                ? hudLogo : LoadAtlasRegion(data, atlas, x, y, width, height, owned),
            (atlas, uv) => Pal5NativeTexture.Region(data, atlas,
                new FVector4(uv.U0, uv.V0, uv.U1 - uv.U0, uv.V1 - uv.V0), true, owned, out _),
            placed, warning => UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", warning));
        PalWidget? widget = PalWidget.CreateJsonWidget(layout.Json, 200);
        if (widget == null)
        {
            foreach (UTexture2D texture in owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
            return null;
        }

        foreach (var (id, texture, alpha) in placed)
        {
            widget.SetElementImage(id, texture, 0f, 0f, 1f, 1f);
            if (alpha < 1) widget.SetElementRenderOpacity(id, alpha);
        }
        var menu = new Pal5TitleMenu(widget, owned);
        if (layout.HasLogo && Environment.GetEnvironmentVariable("PAL5_TITLE_INTRO") != "0")
            menu._intro = Pal5ScreenEffect.CreateTitle(data, layout.Scale);
        return menu;
    }

    public void AdvanceAnimations(float delta) => _intro?.AdvanceAnimations(delta);

    public bool TickIntro(bool skip)
    {
        if (_intro == null) return false;
        if (skip || _intro.ShouldDismiss())
        {
            _intro.Dispose();
            _intro = null;
        }
        return true;
    }

    public void SetStatus(string text) => Widget.SetElementText("title_error", text);

    public bool ConsumeClicked(out string action)
    {
        if (Widget.ConsumeClickedButton(out FName id))
        {
            // FName display casing can be inherited from unrelated objects.
            action = id.ToString().ToLowerInvariant();
            return true;
        }

        action = string.Empty;
        return false;
    }

    public void Dispose()
    {
        _intro?.Dispose();
        _intro = null;
        PalWidget.RemoveJsonWidget(Widget);
        foreach (UTexture2D texture in _owned) UPal3AssetHelper.ReleaseTransientAsset(texture);
        _owned.Clear();
    }

    internal static UTexture2D? LoadAtlasRegion(Pal5GameData? data, string atlas,
        int x0, int y0, int width, int height, List<UTexture2D> owned)
    {
        if (data == null) return null;
        return Pal5NativeTexture.Region(data, atlas, new FVector4(x0, y0, width, height), false, owned, out _);
    }
}
