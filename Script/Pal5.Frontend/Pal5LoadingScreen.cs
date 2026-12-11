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
/// PAL5 loading screen: per-map <c>load_&lt;map&gt;@.dds</c> art (generic
/// <c>load_putong@</c> fallback) plus a separate info layer with the Chinese
/// map name and a segmented progress bar. Splitting art and info into two
/// widgets keeps the full-screen image from covering the progress UI.
/// </summary>
internal sealed class Pal5LoadingScreen : IDisposable
{
    private const int SegmentCount = 24;
    private const float LogicalWidth = 1280f;
    private const float SegmentWidth = 34f;
    private const float SegmentGap = 4f;

    private readonly URuntimeJsonWidget? _art;
    private readonly UTexture2D? _texture;
    private int _shownSegments = -1;
    private int _shownPercent = -1;

    private Pal5LoadingScreen(URuntimeJsonWidget widget, URuntimeJsonWidget? art, UTexture2D? texture)
    {
        Widget = widget;
        _art = art;
        _texture = texture;
    }

    public URuntimeJsonWidget Widget { get; }

    public static Pal5LoadingScreen? Create(Pal5GameData data, Pal5Scene scene)
    {
        FVector2D viewport = UWidgetLayoutLibrary.ViewportSize;
        double viewportScale = Math.Max(0.001, UWidgetLayoutLibrary.ViewportScale);
        float logicalWidth = (float)(viewport.X / viewportScale);
        float scale = Math.Clamp(logicalWidth / LogicalWidth, 0.5f, 2f);
        // Passive widgets sit above the interactive stack in this runtime, so
        // the full-screen art sheet would cover the progress layer. Keep the
        // art opt-in until the runtime layer ordering is fixed.
        bool useArt = Environment.GetEnvironmentVariable("PAL5_LOADING_ART") == "1";
        DdsImage? art = useArt ? LoadArt(data, scene.Name) : null;
        UTexture2D? texture = art == null
            ? null
            : UPal3AssetHelper.CreateMippedTextureFromRgba(art.Width, art.Height, art.Pixels);
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] loading screen map={scene.Name} art={(art == null ? "none" : art.Width + "x" + art.Height)} " +
            $"texture={texture != null} viewport={viewport.X:0}x{viewport.Y:0} dpi={viewportScale:0.00} scale={scale:0.00}");

        var artRoot = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "border",
                ["id"] = "loading_bg",
                ["anchor"] = "full",
                ["color"] = new JsonArray(0.01, 0.02, 0.025, 1),
            },
            new JsonObject
            {
                ["type"] = "image",
                ["id"] = "loading_art",
                ["anchor"] = "full",
                ["color"] = new JsonArray(1, 1, 1, 1),
            },
        };
        var infoChildren = new JsonArray();
        var infoRoot = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "border",
                ["id"] = "loading_info_bg",
                ["anchor"] = "full",
                ["color"] = new JsonArray(0.01, 0.02, 0.025, 1),
            },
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

        string title = data.Config.MapName(scene.MapId) ?? scene.Name;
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

        URuntimeJsonWidget? artWidget = texture == null
            ? null
            : URuntimeJsonWidgetLibrary.CreatePassiveJsonWidget(
                new JsonObject
                {
                    ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = artRoot },
                }.ToJsonString(), 199);
        URuntimeJsonWidget? infoWidget = URuntimeJsonWidgetLibrary.CreateJsonWidget(
            new JsonObject
            {
                ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = infoRoot },
            }.ToJsonString(), 200);
        if (infoWidget == null)
        {
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", "[pal5] loading widget creation failed");
            if (artWidget != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(artWidget);
            if (texture != null) UPal3AssetHelper.ReleaseTransientAsset(texture);
            return null;
        }

        var screen = new Pal5LoadingScreen(infoWidget, artWidget, texture);
        if (texture != null && artWidget != null)
        {
            (float u0, float v0, float u1, float v1) = CoverUv(art!.Width, art.Height, viewport);
            artWidget.SetElementImage("loading_art", texture, u0, v0, u1, v1);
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
        if (_art != null) URuntimeJsonWidgetLibrary.RemoveJsonWidget(_art);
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

    private static (float U0, float V0, float U1, float V1) CoverUv(int width, int height,
        FVector2D viewport)
    {
        float sourceAspect = width / (float)height;
        float targetAspect = viewport.X > 0 && viewport.Y > 0
            ? (float)viewport.X / (float)viewport.Y
            : sourceAspect;
        if (sourceAspect > targetAspect)
        {
            float crop = (1f - targetAspect / sourceAspect) / 2f;
            return (crop, 0f, 1f - crop, 1f);
        }

        float vertical = (1f - sourceAspect / targetAspect) / 2f;
        return (0f, vertical, 1f, 1f - vertical);
    }
}
