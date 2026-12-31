using System.Numerics;
using Pal.Rendering;
using Pal4.Core.Formats;
using Pal4.Core.Game;

namespace Pal4.Rendering;

/// <summary>Offline snapshot of the same rigid and animated GOB bindings used
/// in the hosts. The caller owns the object archive for one replay.</summary>
public sealed class Pal4PropPlan
{
    private readonly Pal4ObjectAssets _objects;
    private readonly Dictionary<string, (GobPlacement Placement, string Name)> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly Pal4PropInstances _props = new();
    private readonly int _worldDraws;
    public RenderScene Scene { get; private set; }

    private Pal4PropPlan(RenderScene world, Pal4ObjectAssets objects)
    {
        _worldDraws = world.DrawCount;
        Scene = world;
        _objects = objects;
    }

    public static Pal4PropPlan Prepare(RenderScene world, Pal4ObjectAssets objects, IEnumerable<GobPlacement> placements)
    {
        var plan = new Pal4PropPlan(world, objects);
        var draws = new List<StaticDraw>();
        var cache = new Dictionary<(string Folder, string Model, Vector3 Rotation, float Scale), StaticDraw[]>();
        var animatedMeshes = new Dictionary<(string Folder, string Model, int Section), StaticDraw>();

        foreach (var placement in placements)
        {
            if (!placement.HasMesh) continue;
            int first = world.DrawCount + draws.Count;
            if (objects.ReadAnimatedModel(placement) is { Sections.Count: > 0 } animation)
            {
                for (int i = 0; i < animation.Sections.Count; i++)
                {
                    var key = (placement.Folder, placement.Model, i);
                    if (!animatedMeshes.TryGetValue(key, out var draw))
                    {
                        draw = plan.Capture(placement, animation.Sections[i].Mesh, null);
                        animatedMeshes.Add(key, draw);
                    }
                    draws.Add(draw);
                }
                plan._props.Add(placement, first, animation);
            }
            else
            {
                var key = (placement.Folder, placement.Model, placement.Rotation, placement.Scale);
                if (!cache.TryGetValue(key, out var sections))
                {
                    var mesh = objects.ReadModel(placement);
                    if (mesh == null) throw new InvalidDataException($"Missing GOB model {placement.Folder}/{placement.Model}");
                    var local = Pal4PropInstances.LocalMatrix(placement);
                    sections = mesh.Where(s => s.Vertices.Count != 0 && s.Indices.Count != 0)
                        .Select(s => plan.Capture(placement, s, local)).ToArray();
                    cache.Add(key, sections);
                }
                if (sections.Length == 0) continue;
                draws.AddRange(sections);
                plan._props.Add(placement, first, staticBindings: sections.Length);
            }
        }
        if (draws.Count != 0)
            plan.Scene = new RenderScene(world.Batches.Concat(new[] { new RenderBatch(RenderLayer.Object, "props", draws) }));
        return plan;
    }

    private StaticDraw Capture(GobPlacement placement, BspDrawSection section, Matrix4x4? local)
    {
        string name = section.Material.Diffuse;
        string key = name.Length == 0 ? "" : $"gob:{placement.Folder}:{name}";
        if (key.Length > 0) _textures.TryAdd(key, (placement, name));
        return new StaticDraw(RenderMesh.Capture(new Pal4MeshView(section, local)),
            new RenderSurface(key, "", Vector3.One, 1, false) { Technique = "prop" });
    }

    public byte[]? ReadTexture(string name) => _textures.TryGetValue(name, out var source)
        ? _objects.ReadTexture(source.Placement, source.Name) : null;

    public void Advance(RenderInstances instances, int frame, float deltaSeconds)
    {
        if (frame == 0)
        {
            _props.Rewind();
            for (int i = 0; i < _worldDraws; i++) instances.Create(i, Matrix4x4.Identity);
        }
        _props.Tick(instances, null, deltaSeconds);
    }
}
