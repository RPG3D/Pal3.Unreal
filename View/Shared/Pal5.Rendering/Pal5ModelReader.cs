using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;

namespace Pal5.Rendering;

public sealed class RotorModel
{
    public Vector3 Pivot;
    public float DegreesPerSecond;
    public float PlaybackSpeed = 1f;
    public (float Time, float Radians)[] Keys = [];
    public List<Pal5ActorSection> Sections = [];
}

public sealed class AnimatedPropModel
{
    public Pal5ActorModel Model = null!;
    public Pal4Animation Clip = null!;
    public float Speed = 1f;
    public bool Loop = true;
    public Vector3 Root;
}

public sealed class Pal5StaticModel
{
    public List<Pal5StaticSection> Sections = [];
    public List<Pal5TreeCard> Cards = [];
    public List<Pal5Spray> Spray = [];
    public RotorModel? Rotor;
    public AnimatedPropModel? AnimatedProp;
    public Vector3 Root;
}

/// <summary>Prepare DFF sections, animation bindings and tree cards for a scene or title.</summary>
public static class Pal5ModelReader
{
    public static Pal5StaticModel? Read(Pal5GameData data, uint assetId, bool titleFx = false)
    {
        byte[]? bytes = data.LoadModel(assetId, out _);
        if (bytes == null) return null;

        IReadOnlyList<DffClump> clumps = DffReader.Read(bytes);
        var sections = new List<Pal5StaticSection>();
        var cards = new List<Pal5TreeCard>();
        var beams = new List<Pal5StaticSection>();
        var spray = new List<Pal5Spray>();
        Pal5AssetItem item = data.FindAsset(assetId)!;
        Vector3 root = clumps.Count == 1 && clumps[0].Frames.Count > 0
            ? Pal5DffUtil.Vector(clumps[0].Frames[0].Position) : Vector3.Zero;
        RotorModel? rotor = null;
        AnimatedPropModel? animated = null;
        if (clumps.Count == 1 && (item.PropAnimation != null ||
                clumps[0].Geometries.Any(g => g.Extensions.Any(x => x.Type == 0x116))))
            (rotor, animated) = ReadPropAnimation(data, item, bytes, root);

        var tracks = new Dictionary<string, Vector2>();
        if (item.UvAnimationPath.Length > 0 && data.Vfs.Exists("/Model/" + item.UvAnimationPath))
        {
            try { tracks = Pal5UvAnimation.Read(data.Vfs.ReadAllBytes("/Model/" + item.UvAnimationPath)); }
            catch (InvalidDataException) { }
        }

        foreach (DffClump clump in clumps)
        {
            foreach (DffAtomic atomic in clump.Atomics)
            {
                DffGeometry geometry = clump.Geometries[atomic.Geometry];
                // Rocks and fences can have textured helper hulls; [ST]
                // geometry is a flat shadow decal, not a surface.
                if (geometry.UserData.Any(array => array.Strings.Any(name =>
                        name.StartsWith("[^]", StringComparison.Ordinal) ||
                        name.StartsWith("[^~]", StringComparison.Ordinal) ||
                        name.StartsWith("[ST]", StringComparison.Ordinal)))) continue;
                Matrix4x4 frame = Pal5DffUtil.FrameWorld(clump.Frames, atomic.Frame);
                foreach (RwbsChunk extension in atomic.Extensions)
                    if (Pal5Spray.Read(bytes, extension, frame) is { } emitter) spray.Add(emitter);
                if (rotor != null && geometry.Extensions.Any(x => x.Type == 0x116)) continue;
                bool actorSection = geometry.Vertices.Count == geometry.VertexCount &&
                    geometry.Triangles.Count != 0 && geometry.TexCoords.Count != 0;
                if (animated != null && actorSection) continue;
                if (geometry.Vertices.Count != geometry.VertexCount || geometry.Triangles.Count == 0) continue;
                if (clump.Frames.Count > 0 && Pal5TreeCard.Read(data.UvList, geometry, frame,
                        Pal5DffUtil.Vector(clump.Frames[0].Position)) is { } card)
                {
                    cards.Add(card);
                    continue;
                }
                if (geometry.TexCoords.Count == 0)
                {
                    Pal5StaticSection? foliage = Pal5StaticGeometry.BuildFoliageSection(data, geometry, frame);
                    if (foliage != null) sections.Add(foliage);
                    continue;
                }

                foreach (Pal5StaticSection section in Pal5StaticGeometry.BuildSections(bytes, geometry, frame, tracks,
                             titleFx: titleFx && assetId is 8000 or 7007))
                    (section.BeamFrame.HasValue ? beams : sections).Add(section);
            }
        }

        var model = new Pal5StaticModel
        {
            Sections = Pal5StaticGeometry.Combine(sections, beams),
            Cards = cards,
            Spray = spray,
            Rotor = rotor,
            AnimatedProp = animated,
            Root = root,
        };
        return model;
    }

    private static (RotorModel? Rotor, AnimatedPropModel? Animated) ReadPropAnimation(
        Pal5GameData data, Pal5AssetItem item, byte[] bytes, Vector3 root)
    {
        if (item.PropAnimationPath is not { } path ||
            !(path.StartsWith("BuildingP5/", StringComparison.OrdinalIgnoreCase) ||
              path.StartsWith("BuildingP5W/", StringComparison.OrdinalIgnoreCase)) ||
            !data.Vfs.Exists("/Model/" + path)) return default;
        try
        {
            var clip = Pal4Animation.Read(data.Vfs.ReadAllBytes("/Model/" + path));
            var model = Pal5ActorModel.Read(bytes);
            float speed = item.PropAnimation?.Speed ?? 1f;
            if (model.TryReadRotor(clip, out Vector3 pivot, out float rate, out var keys))
            {
                return (new RotorModel
                {
                    Pivot = pivot,
                    DegreesPerSecond = rate * speed,
                    PlaybackSpeed = speed,
                    Keys = keys,
                    Sections = model.Sections.Where(section => section.IsSkinned).ToList(),
                }, null);
            }
            if (model.Sections.Count == 0) return default;
            bool loop = item.PropAnimation?.Loop ?? true;
            model.Sample(clip, 0f);
            return (null, new AnimatedPropModel
            {
                Model = model,
                Clip = clip,
                Speed = speed,
                Loop = loop,
                Root = root,
            });
        }
        catch (InvalidDataException) { /* Unsupported prop animation. Keep the static model. */ }
        return default;
    }
}
