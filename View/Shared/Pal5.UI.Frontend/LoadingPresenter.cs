using System.Text.Json.Nodes;
using PalUiFramework;

namespace Pal5.UI.Frontend;

public sealed class LoadingPresenter(UiDocument view, string title, float maxStep = .06f)
{
    private float _shownProgress = -1;
    private int _shownPercent = -1;
    private string? _detail;

    public void SetProgress(float progress, string detail, bool finish = false)
    {
        if (!float.IsFinite(progress)) return;
        float next = finish ? 1 : Math.Min(Math.Clamp(progress, 0, 1), Math.Max(0, _shownProgress) + maxStep);
        if (next > _shownProgress + .0001f || finish)
        {
            _shownProgress = next;
            view.SetProgress("loading_progress", next);
            int percent = (int)MathF.Round(next * 100);
            if (percent != _shownPercent)
            {
                _shownPercent = percent;
                view.SetText("loading_percent", $"{percent}%");
            }
        }
        if (_detail == detail) return;
        _detail = detail;
        view.SetText("loading_status", $"{title}　{detail}");
    }

    public static string[] ArtCandidates(string scene) =>
        ["load_" + scene, "load_" + scene + "2", "load_putong", "load_putong2", "EXJ_LOADING2", "lod_xueshilu"];

    public static string Build(float logicalWidth, bool hasArt)
    {
        float scale = Math.Clamp(logicalWidth / 1280f, .5f, 2f);
        float left = logicalWidth * 0.03f;
        float barWidth = logicalWidth * 0.44f;
        var children = new JsonArray();
        if (!hasArt)
        {
            children.Add(new JsonObject
            {
                ["type"] = "border",
                ["id"] = "loading_fallback",
                ["anchor"] = "full",
                ["color"] = new JsonArray(0.82, 0.79, 0.72, 1),
            });
        }
        else
        {
            children.Add(new JsonObject
            {
                ["type"] = "image",
                ["id"] = "loading_art",
                ["anchor"] = "full",
                ["color"] = new JsonArray(1, 1, 1, 1),
            });
        }
        children.Add(new JsonObject
        {
            ["type"] = "text",
            ["id"] = "loading_status",
            ["anchor"] = "bottom_left",
            ["position"] = new JsonArray(left, -46 * scale),
            ["size"] = new JsonArray(logicalWidth * 0.94f, 44 * scale),
            ["text"] = string.Empty,
            ["fontSize"] = MathF.Max(16f, 24f * scale),
            ["align"] = "left",
            ["color"] = new JsonArray(0, 0, 0, 1),
            ["shadowOffset"] = new JsonArray(1, 1),
            ["shadowColor"] = new JsonArray(1, 1, 1, 0.65),
        });
        children.Add(new JsonObject
        {
            ["type"] = "progressbar",
            ["id"] = "loading_progress",
            ["anchor"] = "bottom_left",
            ["position"] = new JsonArray(left, -32 * scale),
            ["size"] = new JsonArray(barWidth, MathF.Max(5f, 8f * scale)),
            ["fillColor"] = new JsonArray(0.56, 0.36, 0.91, 1),
        });
        children.Add(new JsonObject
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
        });

        return new JsonObject
        {
            ["root"] = new JsonObject { ["type"] = "canvas", ["children"] = children }
        }.ToJsonString();
    }

    public static (float U0, float V0, float U1, float V1) CoverUv(int width, int height, bool transparentCorner,
        double viewportWidth, double viewportHeight)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        // Retail load_* sheets use the upper-left 1440x900 of a 2048x1024
        // texture. Exclude transparent padding before fitting the viewport.
        int w = width, h = height;
        if (w == 2048 && h == 1024 && transparentCorner)
        {
            w = 1440;
            h = 900;
        }
        double aspect = viewportWidth > 0 && viewportHeight > 0 ? viewportWidth / viewportHeight : (double)w / h;
        float dx = (float)Math.Max(0, (w - h * aspect) / 2);
        float dy = (float)Math.Max(0, (h - w / aspect) / 2);
        return (dx / width, dy / height, (w - dx) / width, (h - dy) / height);
    }
}
