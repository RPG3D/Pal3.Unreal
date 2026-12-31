using System.Globalization;
using System.Numerics;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

/// <summary>Map-wide selection shared by the native upload cursors. The caller
/// owns the destination lists and clears them on completion or cancellation.</summary>
public static class Pal5WorldPlan
{
    public static bool GrassEnabled => Environment.GetEnvironmentVariable("PAL5_GRASS_BLADES") != "0";

    public static (int EmptyPatches, int GrassPatches) Collect(Pal5Scene scene,
        List<(Pal5MapBlock Block, Pal5TerrainPatch Patch)> terrain, List<Pal5Node> nodes)
    {
        terrain.Clear();
        nodes.Clear();
        bool includeTerrain = Environment.GetEnvironmentVariable("PAL5_TERRAIN") != "0";
        bool grass = GrassEnabled;
        int skipped = 0, withGrass = 0;
        foreach (var block in scene.Blocks)
        foreach (var patch in block.Terrain.Patches)
        {
            if (grass && Pal5Vegetation.HasGrass(patch)) ++withGrass;
            if (!includeTerrain) continue;
            if (Pal5TerrainMesh.Empty(patch)) { ++skipped; continue; }
            if (!Pal5TerrainMesh.BelowWorld(patch)) terrain.Add((block, patch));
        }
        nodes.AddRange(Objects(scene));
        return (skipped, withGrass);
    }

    // The historical upload radius is a coarse data filter in map coordinates.
    // Camera-dependent visibility still belongs to the renderer.
    public static IEnumerable<Pal5Node> Objects(Pal5Scene scene)
    {
        if (Environment.GetEnvironmentVariable("PAL5_OBJECTS") == "0") yield break;
        float radius = float.TryParse(Environment.GetEnvironmentVariable("PAL5_CULL_DISTANCE"),
            NumberStyles.Float, CultureInfo.InvariantCulture, out float limit) && limit > 0 ? limit : 20000f;
        foreach (var node in scene.Nod.Nodes)
        {
            var position = new Vector2(node.Position.X, node.Position.Z);
            if (Vector2.Distance(position, new Vector2(3000, 4000)) <= radius) yield return node;
        }
    }
}
