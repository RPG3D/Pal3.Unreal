namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using UnrealSharp.RuntimeAssets;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

/// <summary>Full-screen art, stage label and continuous progress with a fixed percentage column.</summary>
internal sealed class Pal5LoadingScreen : IDisposable
{
    private readonly string _title;
    private readonly UTexture2D? _texture;
    private float _shownProgress = -1f;
    private int _shownPercent = -1;
    private string? _detail;

    private Pal5LoadingScreen(URuntimeJsonWidget widget, UTexture2D? texture, string title)
    {
        Widget = widget;
        _title = title;
        _texture = texture;
    }

    public URuntimeJsonWidget Widget { get; }

    public static Pal5LoadingScreen? Create(Pal5GameData data, Pal5Scene scene)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float logicalWidth = (float)(viewport.X / viewportScale);
        float scale = Math.Clamp(logicalWidth / 1280f, 0.5f, 2f);
        bool useArt = Environment.GetEnvironmentVariable("PAL5_LOADING_ART") != "0";
        FRuntimeTextureInfo art = default;
        UTexture2D? texture = useArt ? LoadArt(data, scene.Name, out art) : null;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] loading screen map={scene.Name} art={(texture == null ? "none" : art.Width + "x" + art.Height)} " +
            $"texture={texture != null} viewport={viewport.X:0}x{viewport.Y:0} dpi={viewportScale:0.00} scale={scale:0.00}");

        float left = logicalWidth * 0.03f;
        float barWidth = logicalWidth * 0.44f;
        var infoRoot = new JsonArray
        {
            texture == null
                ? new JsonObject { ["type"] = "border", ["anchor"] = "full",
                    ["color"] = new JsonArray(0.82, 0.79, 0.72, 1) }
                : new JsonObject { ["type"] = "image", ["id"] = "loading_art", ["anchor"] = "full",
                    ["color"] = new JsonArray(1, 1, 1, 1) },
            new JsonObject
            {
                ["type"] = "text",
                ["id"] = "loading_status",
                ["anchor"] = "bottom_left",
                ["position"] = new JsonArray(left, -46 * scale),
                ["size"] = new JsonArray(logicalWidth * 0.94f, 44 * scale),
                ["text"] = "",
                ["fontSize"] = MathF.Max(16f, 24f * scale),
                ["align"] = "left",
                ["color"] = new JsonArray(0, 0, 0, 1),
                ["shadowOffset"] = new JsonArray(1, 1),
                ["shadowColor"] = new JsonArray(1, 1, 1, 0.65),
            },
            new JsonObject
            {
                ["type"] = "progressbar",
                ["id"] = "loading_progress",
                ["anchor"] = "bottom_left",
                ["position"] = new JsonArray(left, -32 * scale),
                ["size"] = new JsonArray(barWidth, MathF.Max(5f, 8f * scale)),
                ["fillColor"] = new JsonArray(0.56, 0.36, 0.91, 1),
            },
            new JsonObject
            {
                ["type"] = "text",
                ["id"] = "loading_percent",
                ["anchor"] = "bottom_left",
                ["position"] = new JsonArray(left + 14 * scale + barWidth, -19 * scale),
                ["size"] = new JsonArray(90 * scale, 34 * scale),
                ["text"] = "0%",
                ["fontSize"] = MathF.Max(14f, 22f * scale),
                ["align"] = "left",
                ["color"] = new JsonArray(0.045, 0.015, 0.075, 1),
                ["shadowOffset"] = new JsonArray(1, 1),
                ["shadowColor"] = new JsonArray(1, 1, 1, 0.65),
            },
        };
        string title = data.Config.MapName(scene.MapId) ?? scene.Info?.DisplayName ?? scene.Name;
        URuntimeJsonWidget? infoWidget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            new JsonObject
            {
                ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = infoRoot },
            }.ToJsonString(), 200);
        if (infoWidget == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] loading widget creation failed");
            if (texture != null) UPal3AssetHelper.ReleaseTransientAsset(texture);
            return null;
        }

        var screen = new Pal5LoadingScreen(infoWidget, texture, title);
        if (texture != null)
        {
            (float u0, float v0, float u1, float v1) = CoverUv(art, viewport);
            infoWidget.SetElementImage("loading_art", texture, u0, v0, u1, v1);
        }

        screen.SetProgress(0f, "正在准备场景");
        return screen;
    }

    public void SetProgress(float progress, string detail)
    {
        // A later loading stage may report a smaller local fraction.
        progress = Math.Clamp(progress, 0f, 1f);
        if (progress > _shownProgress)
        {
            _shownProgress = progress;
            Widget.SetElementProgress("loading_progress", progress);
            int percent = (int)MathF.Round(progress * 100f);
            if (percent != _shownPercent)
            {
                _shownPercent = percent;
                Widget.SetElementText("loading_percent", $"{percent}%");
            }
        }
        if (_detail == detail) return;
        _detail = detail;
        Widget.SetElementText("loading_status", $"{_title}　{detail}");
    }

    public void Dispose()
    {
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        if (_texture != null) UPal3AssetHelper.ReleaseTransientAsset(_texture);
    }

    private static UTexture2D? LoadArt(Pal5GameData data, string sceneName, out FRuntimeTextureInfo info)
    {
        string[] candidates =
        [
            "load_" + sceneName,
            "load_" + sceneName + "2",
            "load_putong",
            "load_putong2",
            "EXJ_LOADING2",
            "lod_xueshilu",
        ];
        foreach (string name in candidates)
        {
            var image = Pal5NativeTexture.Load(data, data.OverlayPath(name), out info);
            if (image != null) return image;
        }

        info = default;
        return null;
    }

    private static (float U0, float V0, float U1, float V1) CoverUv(FRuntimeTextureInfo art, FVector2D viewport)
    {
        // Retail load_* sheets use the upper-left 1440x900 of a 2048x1024
        // texture. Exclude transparent padding before fitting the viewport.
        int w = art.Width, h = art.Height;
        if (w == 2048 && h == 1024 && art.TransparentCorner)
        {
            w = 1440;
            h = 900;
        }
        double aspect = viewport.X > 0 && viewport.Y > 0 ? viewport.X / viewport.Y : (double)w / h;
        float dx = (float)Math.Max(0, (w - h * aspect) / 2);
        float dy = (float)Math.Max(0, (h - w / aspect) / 2);
        return (dx / art.Width, dy / art.Height, (w - dx) / art.Width, (h - dy) / art.Height);
    }
}
