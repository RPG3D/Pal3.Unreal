namespace ManagedSharpDemo;

using System.Text.Json.Nodes;
using Pal4.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeWidgetLayout;
using UnrealSharp.SharpDemo;
using UnrealSharp.UMG;

/// <summary>
/// Keep artwork and progress on the same canvas so viewport layer ordering
/// cannot hide the progress panel behind a full-screen passive widget.
/// </summary>
internal sealed class Pal5LoadingScreen : IDisposable
{
    private const int SegmentCount = 24;
    private const float LogicalWidth = 1280f;
    private const float SegmentWidth = 34f;
    private const float SegmentGap = 4f;

    private readonly UTexture2D? _texture;
    private int _shownSegments = -1;
    private int _shownPercent = -1;

    private Pal5LoadingScreen(URuntimeJsonWidget widget, UTexture2D? texture)
    {
        Widget = widget;
        _texture = texture;
    }

    public URuntimeJsonWidget Widget { get; }

    public static Pal5LoadingScreen? Create(Pal5GameData data, Pal5Scene scene)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float logicalWidth = (float)(viewport.X / viewportScale);
        float scale = Math.Clamp(logicalWidth / LogicalWidth, 0.5f, 2f);
        bool useArt = Environment.GetEnvironmentVariable("PAL5_LOADING_ART") != "0";
        DdsImage? art = useArt ? LoadArt(data, scene.Name) : null;
        UTexture2D? texture = art == null
            ? null
            : UPal3AssetHelper.CreateMippedTextureFromRgba(art.Width, art.Height, art.Pixels);
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] loading screen map={scene.Name} art={(art == null ? "none" : art.Width + "x" + art.Height)} " +
            $"texture={texture != null} viewport={viewport.X:0}x{viewport.Y:0} dpi={viewportScale:0.00} scale={scale:0.00}");

        var infoChildren = new JsonArray();
        var infoRoot = new JsonArray
        {
            texture == null
                ? new JsonObject { ["type"] = "border", ["anchor"] = "full",
                    ["color"] = new JsonArray(0.01, 0.02, 0.025, 1) }
                : new JsonObject { ["type"] = "image", ["id"] = "loading_art", ["anchor"] = "full",
                    ["color"] = new JsonArray(1, 1, 1, 1) },
            new JsonObject
            {
                ["type"] = "border",
                ["id"] = "loading_panel",
                ["anchor"] = "bottom_center",
                ["position"] = new JsonArray(0, 0),
                ["size"] = new JsonArray(LogicalWidth * scale, 150f * scale),
                ["color"] = new JsonArray(0.005f, 0.015f, 0.018f, 0.82f),
                ["child"] = new JsonObject
                {
                    ["type"] = "canvas",
                    ["children"] = infoChildren,
                },
            },
        };

        string title = data.Config.MapName(scene.MapId) ?? scene.Info?.DisplayName ?? scene.Name;
        infoChildren.Add(new JsonObject
        {
            ["type"] = "text",
            ["id"] = "loading_title",
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(40f * scale, 14f * scale),
            ["size"] = new JsonArray(520f * scale, 40f * scale),
            ["text"] = title,
            ["fontSize"] = MathF.Max(18f, 30f * scale),
            ["align"] = "left",
            ["color"] = new JsonArray(0.94, 0.85, 0.62, 1),
            ["shadowOffset"] = new JsonArray(2, 2),
            ["shadowColor"] = new JsonArray(0, 0, 0, 0.85f),
        });
        infoChildren.Add(new JsonObject
        {
            ["type"] = "text",
            ["id"] = "loading_status",
            ["anchor"] = "top_left",
            ["position"] = new JsonArray(40f * scale, 58f * scale),
            ["size"] = new JsonArray(900f * scale, 30f * scale),
            ["text"] = "正在准备场景… 0%",
            ["fontSize"] = MathF.Max(14f, 20f * scale),
            ["align"] = "left",
            ["color"] = new JsonArray(0.82, 0.90, 0.84, 1),
        });

        float totalWidth = SegmentCount * SegmentWidth + (SegmentCount - 1) * SegmentGap;
        float startX = (LogicalWidth - totalWidth) / 2f;
        for (int i = 0; i < SegmentCount; i++)
        {
            infoChildren.Add(new JsonObject
            {
                ["type"] = "border",
                ["id"] = "loading_seg_" + i,
                ["anchor"] = "top_left",
                ["position"] = new JsonArray(
                    (startX + i * (SegmentWidth + SegmentGap)) * scale,
                    108f * scale),
                ["size"] = new JsonArray(SegmentWidth * scale, 9f * scale),
                ["color"] = new JsonArray(0.88, 0.72, 0.40, 0.95f),
            });
        }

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

        var screen = new Pal5LoadingScreen(infoWidget, texture);
        if (texture != null)
        {
            (float u0, float v0, float u1, float v1) = CoverUv(art!, viewport);
            infoWidget.SetElementImage("loading_art", texture, u0, v0, u1, v1);
        }

        screen.SetProgress(0f, "正在准备场景");
        return screen;
    }

    public void SetProgress(float progress, string detail)
    {
        int percent = Math.Clamp((int)MathF.Round(progress * 100f), 0, 100);
        if (percent != _shownPercent)
        {
            _shownPercent = percent;
            Widget.SetElementText("loading_status",
                string.IsNullOrWhiteSpace(detail) ? $"{percent}%" : $"{detail}… {percent}%");
        }

        int segments = Math.Clamp((int)MathF.Ceiling(progress * SegmentCount), 0, SegmentCount);
        if (segments == _shownSegments) return;
        _shownSegments = segments;
        for (int i = 0; i < SegmentCount; i++)
            Widget.SetElementVisible("loading_seg_" + i, i < segments);
    }

    public void Dispose()
    {
        URuntimeJsonWidgetLibrary.RemoveJsonWidget(Widget);
        if (_texture != null) UPal3AssetHelper.ReleaseTransientAsset(_texture);
    }

    private static DdsImage? LoadArt(Pal5GameData data, string sceneName)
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
            DdsImage? image = data.LoadUiOverlay(name);
            if (image != null) return image;
        }

        return null;
    }

    private static (float U0, float V0, float U1, float V1) CoverUv(DdsImage art, FVector2D viewport)
    {
        // Retail load_* sheets use the upper-left 1440x900 of a 2048x1024
        // texture. Exclude transparent padding before fitting the viewport.
        int w = art.Width, h = art.Height;
        if (w == 2048 && h == 1024 && art.Pixels[^1] == 0)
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
