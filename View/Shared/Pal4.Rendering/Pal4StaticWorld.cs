using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Shared plan for opaque and alpha BSP sections, sky and vegetation.
/// Water, animated props and explicit translucent overlays are separate passes.</summary>
public sealed class Pal4StaticWorld
{
    public RenderScene Scene { get; }
    public bool HasSky { get; }
    public Pal4FogSettings Fog { get; }

    private Pal4StaticWorld(RenderScene scene, bool hasSky, Pal4FogSettings fog)
        => (Scene, HasSky, Fog) = (scene, hasSky, fog);

    public static Pal4StaticWorld Prepare(Pal4WorldAssets assets, bool includeFog, Action<string>? report = null,
        bool hideSky = false, string? vegetation = null)
    {
        var batches = new List<RenderBatch>();
        var fog = includeFog ? assets.ReadFog() : Pal4FogSettings.None;
        bool hasSky = false;
        void Add(RenderLayer layer, string path, IReadOnlyList<BspDrawSection> sections)
        {
            var draws = new List<StaticDraw>(sections.Count);
            var tracks = layer == RenderLayer.World ? null : Pal4MaterialMotion.Read(assets, path, report);
            for (int i = 0; i < sections.Count; i++)
            {
                var section = sections[i];
                if (section.Vertices.Count == 0 && section.Indices.Count == 0) continue;
                try
                {
                    var surface = Pal4MaterialMotion.Surface(assets, section, tracks, layer == RenderLayer.Sky);
                    draws.Add(new StaticDraw(Mesh(section), surface));
                }
                catch (InvalidDataException e) when (report != null)
                {
                    report($"{path} section {i} ({section.Material.Diffuse}): {e.Message}");
                }
            }
            if (draws.Count > 0) batches.Add(new RenderBatch(layer, path, draws));
        }

        try { Add(RenderLayer.World, assets.Path, assets.BuildSections()); }
        catch (Exception e) when (report != null && (e is IOException or InvalidDataException))
        {
            report($"{assets.Path} BSP: {e.Message}");
        }
        try
        {
            foreach (var background in assets.ReadBackgrounds(vegetation))
            {
                // Keep the authored sky flag even when a diagnostic hides its draw.
                hasSky |= background.IsSky;
                if (hideSky && background.IsSky) continue;
                Add(background.IsSky ? RenderLayer.Sky : RenderLayer.Background,
                    background.Path, background.Sections);
            }
        }
        catch (Exception e) when (report != null && (e is IOException or InvalidDataException))
        {
            report($"{assets.Path} backgrounds: {e.Message}");
        }
        return new Pal4StaticWorld(new RenderScene(batches), hasSky, fog);
    }

    // Material names sometimes refer to wood, even when prefixed with SHUI.
    // Only the explicit water pass applies animated water parameters.
    public static RenderSurface Surface(BspMaterialBinding material, BspLightmapSettings lighting, bool sky) =>
        new(material.Diffuse ?? "", sky ? "" : material.Lightmap ?? "", lighting.Tint, lighting.Brightness, sky);

    private static RenderMesh Mesh(BspDrawSection section)
    {
        var vertices = new RenderVertex[section.Vertices.Count];
        for (int i = 0; i < vertices.Length; ++i)
            vertices[i] = Pal4MeshView.Read(section.Vertices[i]);
        return new RenderMesh(vertices, section.Indices.ToArray());
    }
}
