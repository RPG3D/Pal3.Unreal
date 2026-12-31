namespace ManagedPalUnreal;

using Pal5.UI.Frontend;
using UnrealSharp.RuntimeAssets;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using PalUnreal.UI;
using UnrealSharp.PalUnreal;
using UnrealSharp.UMG;

/// <summary>Full-screen art, stage label and continuous progress with a fixed percentage column.</summary>
internal sealed class Pal5LoadingScreen : IDisposable
{
    private readonly UTexture2D? _texture;
    private readonly LoadingPresenter _presenter;

    private Pal5LoadingScreen(PalWidget widget, UTexture2D? texture, string title, int mapId)
    {
        Widget = widget;
        _presenter = new LoadingPresenter(widget.Document, title);
        _texture = texture;
        MapId = mapId;
    }

    public PalWidget Widget { get; }
    public int MapId { get; }

    public static Pal5LoadingScreen? Create(Pal5GameData data, Pal5Scene scene) =>
        Create(data, scene.MapId, scene.Name, scene.Info?.DisplayName);

    public static Pal5LoadingScreen? Create(Pal5GameData data, int mapId, string sceneName,
        string? displayName, int zOrder = 200)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float logicalWidth = (float)(viewport.X / viewportScale);
        float scale = Math.Clamp(logicalWidth / 1280f, 0.5f, 2f);
        bool useArt = Environment.GetEnvironmentVariable("PAL5_LOADING_ART") != "0";
        FRuntimeTextureInfo art = default;
        UTexture2D? texture = useArt ? LoadArt(data, sceneName, out art) : null;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] loading screen map={sceneName} art={(texture == null ? "none" : art.Width + "x" + art.Height)} " +
            $"texture={texture != null} viewport={viewport.X:0}x{viewport.Y:0} dpi={viewportScale:0.00} scale={scale:0.00}");

        string title = data.Config.MapName(mapId) ?? displayName ?? sceneName;
        var infoWidget = PalWidget.CreateJsonWidget(LoadingPresenter.Build(logicalWidth, texture != null), zOrder);
        if (infoWidget == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] loading widget creation failed");
            if (texture != null) UPal3AssetHelper.ReleaseTransientAsset(texture);
            return null;
        }

        var screen = new Pal5LoadingScreen(infoWidget, texture, title, mapId);
        if (texture != null)
        {
            (float u0, float v0, float u1, float v1) = LoadingPresenter.CoverUv(art.Width, art.Height, art.TransparentCorner, viewport.X, viewport.Y);
            infoWidget.SetElementImage("loading_art", texture, u0, v0, u1, v1);
        }

        screen.SetProgress(0f, "正在准备场景");
        return screen;
    }

    public void SetProgress(float progress, string detail) => _presenter.SetProgress(progress, detail);

    public void Dispose()
    {
        PalWidget.RemoveJsonWidget(Widget);
        if (_texture != null) UPal3AssetHelper.ReleaseTransientAsset(_texture);
    }

    private static UTexture2D? LoadArt(Pal5GameData data, string sceneName, out FRuntimeTextureInfo info)
    {
        foreach (string name in LoadingPresenter.ArtCandidates(sceneName))
        {
            var image = Pal5NativeTexture.Load(data, data.OverlayPath(name), out info);
            if (image != null) return image;
        }

        info = default;
        return null;
    }
}
