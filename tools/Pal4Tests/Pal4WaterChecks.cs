using Pal4.Core.Formats;
using Pal4.Core.Game;

internal static class Pal4WaterChecks
{
    public static void Run(Action<bool, string> check)
    {
        string? root = Environment.GetEnvironmentVariable("PAL4_DATA_PATH");
        if (string.IsNullOrEmpty(root)) return;
        if (Directory.Exists(Path.Combine(root, "gamedata"))) root = Path.Combine(root, "gamedata");
        string world = Path.Combine(root, "PALWorld");

        // Q08 ships both Q08_water.dff (animated streams/waterfalls) and
        // Q08_shui.dff (the lake surface). The latter was not rendered at all
        // before, which left the lake missing.
        using (var q08 = Pal4WorldAssets.Open(Path.Combine(world, "q08.cpk"), "Q08/Q08.bsp"))
        {
            check(q08 != null && q08.WaterSurfacePath?.EndsWith("Q08_shui.dff", StringComparison.OrdinalIgnoreCase) == true,
                "Q08 exposes its separate _shui lake surface");
            check(q08?.ReadWaterSurfaceSections() is { Count: > 0 } lake &&
                lake.All(section => section.Material.Diffuse == "W0001"),
                "Q08's lake surface loads as w0001 sections");
            check(q08?.ReadWaterSections() is { Count: > 0 },
                "Q08 keeps its animated _water stream/waterfall sections");
            int frames = q08 == null ? 0 : Enumerable.Range(1, 30)
                .Count(frame => q08.ReadTextureData($"W{frame:0000}") is { Length: > 0 });
            check(frames == 30,
                $"Q08 ships the 30-frame w0001 water flipbook used as the flow fallback (got {frames})");
        }

        using (var q06 = Pal4WorldAssets.Open(Path.Combine(world, "q06.cpk"), "Q06Q/Q06Q.bsp"))
        {
            check(q06 != null && q06.WaterSurfacePath?.EndsWith("Q06Q_shui.dff", StringComparison.OrdinalIgnoreCase) == true,
                "Q06Q exposes its lotus-pond _shui surface");
            check(q06?.ReadWaterSurfaceSections() is { Count: > 0 } pond &&
                pond.All(section => section.Material.Diffuse == "W0001"),
                "Q06Q's lotus pond loads as w0001 sections");
        }

        // The UVA dictionary is keyed by the DFF material user-data name, not
        // the diffuse texture. Verify the animated water sections really match
        // an authored animation (the flat/silent water bug).
        using (var q08 = Pal4WorldAssets.Open(Path.Combine(world, "q08.cpk"), "Q08/Q08.bsp"))
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (q08?.ReadWaterUva() is { } uva)
            {
                foreach (Pal4UvAnimation animation in UvaFile.Read(uva)) names.Add(animation.Name);
            }

            check(names.Count > 0 && q08?.ReadWaterSections() is { } sections &&
                sections.Any(section => names.Contains(section.Material.Name)),
                "Q08's animated water sections match their UVA material names");
        }
    }
}
