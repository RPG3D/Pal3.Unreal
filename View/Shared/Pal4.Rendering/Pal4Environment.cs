using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Game;

namespace Pal4.Rendering;

public static class Pal4Environment
{
    public static SceneEnvironment FromWorld(Pal4StaticWorld world)
    {
        // Static PAL4 world lighting is baked into the diffuse/lightmap pair.
        string sky = world.Scene.Batches.FirstOrDefault(b => b.Layer == RenderLayer.Sky)?.Source ?? "";
        return new SceneEnvironment(-Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, Vector3.UnitZ,
            Vector3.One, 0, Vector3.One, Vector3.Zero, Fog(world.Fog), sky, 0);
    }

    public static SceneFog Fog(Pal4FogSettings source)
    {
        if (!source.Enabled || Environment.GetEnvironmentVariable("PAL4_DISABLE_FOG") == "1")
            return default;
        float start = Math.Max(0, source.Start);
        // D3D mode 3 is linear. Other modes carry a native density.
        float density = source.Mode == 3 && source.End > source.Start ? 0 : Math.Max(.00001f, source.Density);
        return SceneFog.Create(FogTarget.Scene, new Vector3(source.R, source.G, source.B),
            start, Math.Max(start + 1, source.End), density);
    }
}
