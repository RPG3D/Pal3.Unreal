using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Resolve tracks in the dictionary beside their DFF, never by diffuse texture alone.</summary>
public static class Pal4MaterialMotion
{
    public const int FrameCount = 30;
    public const float FramesPerSecond = 20;
    public static string FrameName(int index) => $"W{index:0000}";

    public static Dictionary<string, UvTrack> Read(Pal4WorldAssets assets, string path, Action<string>? report)
    {
        var tracks = new Dictionary<string, UvTrack>(StringComparer.OrdinalIgnoreCase);
        string source = path.EndsWith(".dff", StringComparison.OrdinalIgnoreCase) ? path[..^4] + ".uva" : path + ".uva";
        try
        {
            if (assets.ReadEntryBytes(source) is { } bytes)
                foreach (var clip in UvaFile.Read(bytes))
                    tracks[clip.Name] = new UvTrack(clip.Duration, time =>
                    {
                        var key = clip.Sample(time);
                        return new UvTransform(key.ScaleX, key.ScaleY, key.OffsetX, key.OffsetY);
                    });
        }
        catch (Exception e) when (e is IOException or InvalidDataException)
        {
            // An optional broken dictionary must not hide the underlying geometry.
            report?.Invoke($"{source}: {e.Message}");
        }
        return tracks;
    }

    public static RenderSurface Surface(Pal4WorldAssets assets, BspDrawSection section,
        Dictionary<string, UvTrack>? tracks, bool sky = false)
    {
        var surface = Pal4StaticWorld.Surface(section.Material, assets.Lighting, sky);
        return tracks != null && tracks.TryGetValue(section.Material.Name, out var track)
            ? surface with { UvAnimation = track } : surface;
    }

    public static IReadOnlyList<Pal4WaterSection> Water(Pal4WorldAssets assets, Action<string> report)
    {
        var sections = new List<Pal4WaterSection>();
        Add(assets.WaterOverlayPath, false);
        if (Environment.GetEnvironmentVariable("PAL4_DISABLE_SHUI") != "1") Add(assets.WaterSurfacePath, true);
        return sections;

        void Add(string? path, bool lake)
        {
            if (path == null) return;
            try
            {
                if (assets.ReadDffSections(path) is not { } draws) return;
                var tracks = Read(assets, path, report);
                foreach (var draw in draws)
                {
                    if (draw.Vertices.Count == 0 || draw.Indices.Count == 0) continue;
                    var surface = Surface(assets, draw, tracks) with { Technique = lake ? "lake" : "water" };
                    sections.Add(new(draw, surface));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                report($"{path}: {e.Message}");
            }
        }
    }
}

public sealed class Pal4WaterSection(BspDrawSection section, RenderSurface surface)
{
    public BspDrawSection Section { get; } = section;
    public RenderSurface Surface { get; } = surface;
    public bool Lake => Surface.Technique == "lake";
    public bool Flipbook => Surface.UvAnimation == null &&
        Surface.Diffuse.Equals("W0001", StringComparison.OrdinalIgnoreCase);
}
