using System.Text.Json.Nodes;

namespace Pal.UI;

/// <summary>
/// Renders the frame-time history into an RGBA buffer for views that draw the
/// profile graph as a texture (Unity Texture2D, Unreal UPal3AssetHelper).
/// </summary>
public static class PerformanceGraph
{
    public const int Width = 302;
    public const int Height = 100;

    private static readonly byte[] Rule = [0x40, 0x51, 0x64, 0xd8];
    private static readonly byte[] Mint = [0x78, 0xeb, 0xcf, 0xff];

    public static void Render(PerformanceProfile profile, int width, int height, byte[] rgba, bool bottomUp)
    {
        if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) return;
        Array.Clear(rgba, 0, width * height * 4);
        if (profile.HistoryCount < 2) return;

        void Plot(int x, int y, byte[] color)
        {
            if (x < 0 || x >= width || y < 0 || y >= height) return;
            int row = bottomUp ? height - 1 - y : y;
            int offset = (row * width + x) * 4;
            rgba[offset] = color[0];
            rgba[offset + 1] = color[1];
            rgba[offset + 2] = color[2];
            rgba[offset + 3] = color[3];
        }

        void Horizontal(double ms, byte[] color)
        {
            int y = MsToY(ms, height);
            for (int x = 0; x < width; x++)
            {
                Plot(x, y, color);
                if (y + 1 < height) Plot(x, y + 1, color);
            }
        }

        void Line(int x0, int y0, int x1, int y1, byte[] color)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int error = dx + dy;
            while (true)
            {
                Plot(x0, y0, color);
                Plot(x0 + 1, y0, color);
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * error;
                if (e2 >= dy) { error += dy; x0 += sx; }
                if (e2 <= dx) { error += dx; y0 += sy; }
            }
        }

        Horizontal(20.0, Rule);
        Horizontal(1000.0 / 30.0, Rule);

        int count = profile.HistoryCount;
        int firstSlot = PerformanceProfile.HistoryCapacity - count;
        int prevX = -1, prevY = 0;
        for (int i = 0; i < count; i++)
        {
            double ms = Math.Clamp(profile.HistoryAt(i), 0f, PerformanceProfile.GraphCeilingMs);
            int slot = firstSlot + i;
            int x = slot * (width - 1) / (PerformanceProfile.HistoryCapacity - 1);
            int y = MsToY(ms, height);
            if (prevX >= 0 && x != prevX) Line(prevX, prevY, x, y, Mint);
            else Plot(x, y, Mint);
            prevX = x;
            prevY = y;
        }
    }

    /// <summary>Top-origin Y coordinate for a frame time, matching the layout labels.</summary>
    public static int MsToY(double ms, int height)
    {
        double span = Math.Max(1, height - 8);
        double y = height - 4 - Math.Clamp(ms, 0, PerformanceProfile.GraphCeilingMs) /
            PerformanceProfile.GraphCeilingMs * span;
        return (int)Math.Round(y);
    }
}

/// <summary>
/// Shared JSON layout for Unity and Unreal profile HUD overlays. Godot draws
/// its StatsHud natively, but uses the same PerformanceProfile model and
/// labels/units. Element ids stay stable so views only bind text values.
/// </summary>
public static class PerformanceHudLayout
{
    public const int PanelWidth = 380;
    public const int PanelX = 16;
    public const int PanelY = 16;
    public const int RowHeight = 31;
    public const int BottomPadding = 24;

    public const string FpsId = "perf_fps";
    public const string FrameId = "perf_frame";
    public const string PeakId = "perf_peak";
    public const string ProcessId = "perf_process";
    public const string PhysicsId = "perf_physics";
    public const string RenderCpuId = "perf_render_cpu";
    public const string GpuId = "perf_gpu";
    public const string DrawCallsId = "perf_draw_calls";
    public const string PrimitivesId = "perf_primitives";
    public const string VramId = "perf_vram";
    public const string RamId = "perf_ram";
    public const string RamPeakId = "perf_ram_peak";
    public const string ManagedId = "perf_managed";
    public const string ViewportId = "perf_viewport";
    public const string StoryDirectorId = "perf_story_director";
    public const string StoryActorsId = "perf_story_actors";
    public const string StoryCameraId = "perf_story_camera";
    public const string StoryWorldId = "perf_story_world";
    public const string StoryHudId = "perf_story_hud";
    public const string GraphId = "perf_graph";

    private static readonly double[] Mint = [0.471, 0.922, 0.812, 1];
    private static readonly double[] Rule = [0.251, 0.318, 0.392, 1];
    private static readonly double[] Label = [0.678, 0.753, 0.827, 1];
    private static readonly double[] Value = [0.949, 0.965, 0.984, 1];

    public static string Build(PerformanceProfile profile)
    {
        var children = new JsonArray();
        int cursor = 2;

        void SingleRow(string label, string id, string initial)
        {
            children.Add(Text(null, label, 17, cursor, 170, RowHeight, 18, Label, "left"));
            children.Add(Text(id, initial, 186, cursor, 179, RowHeight, 18, Value, "right"));
            cursor += RowHeight;
        }

        void Section(string title)
        {
            children.Add(Border(16, cursor + 4, PanelWidth - 32, 1, Rule));
            children.Add(Text(null, title, 17, cursor + 10, 300, RowHeight, 18, Mint, "left"));
            cursor += 10 + RowHeight;
        }

        SingleRow("FPS", FpsId, profile.FpsText);
        SingleRow("Frame", FrameId, profile.FrameText);
        SingleRow("Peak", PeakId, profile.PeakText);
        SingleRow("Process max", ProcessId, profile.ProcessMaxText);
        SingleRow("Physics max", PhysicsId, profile.PhysicsMaxText);
        SingleRow("Render CPU", RenderCpuId, profile.RenderCpuText);
        SingleRow("Viewport GPU", GpuId, profile.GpuText);

        if (profile.Details)
        {
            Section("RENDER");
            SingleRow("Draw calls", DrawCallsId, profile.DrawCallsText);
            SingleRow("Primitives", PrimitivesId, profile.PrimitivesText);
            SingleRow("VRAM", VramId, profile.VramText);
            SingleRow("RAM", RamId, profile.RamText);
            SingleRow("RAM peak", RamPeakId, profile.RamPeakText);
            SingleRow("C# heap", ManagedId, profile.ManagedText);
            SingleRow("Viewport", ViewportId, profile.ViewportText);
        }

        if (profile.Details && profile.HasStory)
        {
            Section("STORY");
            SingleRow("Lua director", StoryDirectorId, profile.StoryDirectorText);
            SingleRow("Actors", StoryActorsId, profile.StoryActorsText);
            SingleRow("Camera", StoryCameraId, profile.StoryCameraText);
            SingleRow("World", StoryWorldId, profile.StoryWorldText);
            SingleRow("HUD", StoryHudId, profile.StoryHudText);
        }

        int height;
        if (profile.Graph)
        {
            Section("FRAME TIME  /  ms");
            int graphTop = cursor;
            children.Add(new JsonObject
            {
                ["type"] = "image",
                ["id"] = GraphId,
                ["position"] = new JsonArray(16, graphTop),
                ["size"] = new JsonArray(PerformanceGraph.Width, PerformanceGraph.Height),
                ["color"] = new JsonArray(1, 1, 1, 1)
            });
            AddScaleLabel(children, "33.3", graphTop, 1000.0 / 30.0);
            AddScaleLabel(children, "20.0", graphTop, 20.0);
            height = graphTop + PerformanceGraph.Height + 23;
        }
        else
        {
            height = cursor + BottomPadding;
        }

        children.Insert(0, Border(0, 0, 3, height, Mint));
        return new JsonObject
        {
            ["root"] = new JsonObject
            {
                ["type"] = "canvas",
                ["children"] = new JsonArray
                {
                    new JsonObject
                    {
                        ["type"] = "border",
                        ["position"] = new JsonArray(PanelX, PanelY),
                        ["size"] = new JsonArray(PanelWidth, height),
                        ["color"] = new JsonArray(0.047, 0.082, 0.129, 0.902),
                        ["child"] = new JsonObject
                        {
                            ["type"] = "canvas",
                            ["children"] = children
                        }
                    }
                }
            }
        }.ToJsonString();
    }

    private static void AddScaleLabel(JsonArray children, string text, int graphTop, double ms)
    {
        int y = PerformanceGraph.MsToY(ms, PerformanceGraph.Height);
        children.Add(Text(null, text, 322, graphTop + y - 10, 46, 24, 14, Label, "left"));
    }

    private static JsonObject Text(string? id, string text, int x, int y, int width, int height,
        int fontSize, double[] color, string align)
    {
        var element = new JsonObject
        {
            ["type"] = "text",
            ["text"] = text,
            ["fontSize"] = fontSize,
            ["align"] = align,
            ["position"] = new JsonArray(x, y),
            ["size"] = new JsonArray(width, height),
            ["color"] = ToArray(color)
        };
        if (!string.IsNullOrEmpty(id)) element["id"] = id;
        return element;
    }

    private static JsonObject Border(int x, int y, int width, int height, double[] color) => new()
    {
        ["type"] = "border",
        ["position"] = new JsonArray(x, y),
        ["size"] = new JsonArray(width, height),
        ["color"] = ToArray(color)
    };

    private static JsonArray ToArray(double[] values)
    {
        var array = new JsonArray();
        foreach (double value in values) array.Add(value);
        return array;
    }
}
