namespace Pal5.Core.Game;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;

/// <summary>Shared wing poses per DFF section and deterministic flight paths per NOD instance.</summary>
public sealed class Pal5ButterflyGroup
{
    private const int ButterflyFlapFrames = 24;
    private const string ButterflyFolder = "Effect/LHuiling/EX_hudie";

    public required uint AssetId { get; init; }
    public required string Path { get; init; }
    public required int Section { get; init; }
    public required Pal5ActorSection Source { get; init; }
    private Vector3[][] _frames = [];
    private float _duration;
    private readonly List<ButterflyInstance> _instances = new();
    public int Count => _instances.Count;
    public int GuideCount => _instances.Count(x => x.Path != null);
    private Pal5ButterflyGroup() { }

    public readonly record struct Pose(Vector3[] Vertices, Vector3 Offset, Matrix4x4 Placement, bool Guided)
    {
        public Vector3 WorldVertex(int index) => Vector3.Transform(Vertices[index] + Offset, Placement);
    }

    public Pose Sample(int index, float time)
    {
        var instance = _instances[index];
        int frame = (int)((time + instance.FlapClock) / _duration * _frames.Length) % _frames.Length;
        if (frame < 0) frame += _frames.Length;
        Vector3 offset = default;
        if (instance.Path is { Duration: > 0 } clip)
        {
            float pathTime = (time + instance.PathClock) % clip.Duration;
            if (pathTime < 0) pathTime += clip.Duration;
            offset = Vector3.Transform(clip.Sample(0, pathTime).Translation, instance.PathParent);
        }
        return new(_frames[frame], offset, instance.Placement, instance.Path != null);
    }

    private sealed class ButterflyAsset(Pal5ActorModel model, Pal4Animation clip, string path, Vector3 root)
    {
        public Pal5ActorModel Model { get; } = model;
        public Pal4Animation Clip { get; } = clip;
        public string Path { get; } = path;
        // Model-space pivot used by NodeMatrix's scale-around-root.
        public Vector3 Root { get; } = root;
    }

    private sealed class ButterflyGuide(Pal4Animation clip, Matrix4x4 parent, Vector3 root)
    {
        public Pal4Animation Clip { get; } = clip;
        // Bind world of the first bone's parent; the ANM track is its local.
        public Matrix4x4 Parent { get; } = parent;
        public Vector3 Root { get; } = root;
    }

    private struct ButterflyInstance
    {
        public Matrix4x4 Placement;
        public Pal4Animation? Path;
        public Matrix4x4 PathParent;
        public float PathClock;
        public float FlapClock;
    }

    /// <summary>The flap model a hudie asset drives, or null for other models.</summary>
    public static string? FlapPath(string path)
    {
        if (!path.Contains(ButterflyFolder, StringComparison.OrdinalIgnoreCase)) return null;
        if (!path.EndsWith(".dff", StringComparison.OrdinalIgnoreCase)) return null;
        int at = path.IndexOf("EX_hudie", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        string stem = path[..^4];
        int guide = stem.IndexOf("_path", at, StringComparison.OrdinalIgnoreCase);
        return (guide < 0 ? stem : stem[..guide]) + ".dff";
    }

    // Deterministic per-instance phase in [0,1): retail seeds each particle
    // differently, and NOD nodes carry no phase of their own.
    private static float ButterflyPhase(Vector3 position, float salt)
    {
        float value = MathF.Sin(position.X * 0.0173f + position.Z * 0.0311f + position.Y * 0.0119f + salt) * 43758.5453f;
        return value - MathF.Floor(value);
    }

    public static IReadOnlyList<Pal5ButterflyGroup> Build(Pal5GameData data, IEnumerable<Pal5Node> placements,
        Action<string>? warn = null)
    {
        var byPath = new Dictionary<string, Pal5AssetItem>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<(Pal5Node Node, uint FlapId, uint GuideId, bool IsPath)>();
        foreach (var node in placements)
        {
            string path = data.FindAsset(node.AssetId)?.NormalizedPath ?? string.Empty;
            string? flapPath = FlapPath(path);
            if (flapPath == null) continue;
            if (byPath.Count == 0)
                foreach (var item in data.RoleIndex.Items.Values)
                    byPath.TryAdd(item.NormalizedPath, item);
            if (!byPath.TryGetValue(flapPath, out var flap)) continue;
            bool isPath = path.Contains("_path", StringComparison.OrdinalIgnoreCase);
            nodes.Add((node, flap.Id, node.AssetId, isPath));
        }
        if (nodes.Count == 0) return [];

        var assets = new Dictionary<uint, ButterflyAsset>();
        foreach (uint id in nodes.Select(node => node.FlapId).Distinct().ToArray())
        {
            try
            {
                byte[]? bytes = data.LoadModel(id, out string path);
                if (bytes == null) continue;
                IReadOnlyList<DffClump> clumps = DffReader.Read(bytes);
                if (clumps.Count == 0 || clumps[0].Frames.Count == 0) continue;
                var model = Pal5ActorModel.Read(bytes);
                byte[]? anim = data.LoadAnimation(id, 0, out _);
                if (anim == null) continue;
                var clip = Pal4Animation.Read(anim);
                if (clip.Duration <= 0f || clip.Tracks.Count != model.BoneCount) continue;
                Vector3 root = Pal5DffUtil.Vector(clumps[0].Frames[0].Position);
                assets[id] = new ButterflyAsset(model, clip, path, root);
            }
            catch (InvalidDataException error)
            {
                warn?.Invoke($"[pal5] butterfly {id}: {error.Message}");
            }
        }
        if (assets.Count == 0) return [];

        var guides = new Dictionary<uint, ButterflyGuide>();
        foreach (uint id in nodes.Where(node => node.IsPath).Select(node => node.GuideId).Distinct().ToArray())
        {
            try
            {
                byte[]? bytes = data.LoadModel(id, out _);
                if (bytes == null) continue;
                IReadOnlyList<DffClump> clumps = DffReader.Read(bytes);
                if (clumps.Count == 0 || clumps[0].Frames.Count == 0) continue;
                DffClump clump = clumps[0];
                int bone = clump.BoneFrames is { Count: > 0 } bones ? bones[0] : -1;
                int parent = bone >= 0 && bone < clump.Frames.Count ? clump.Frames[bone].Parent : -1;
                Matrix4x4 parentWorld = parent >= 0 && parent < clump.Frames.Count
                    ? Pal5DffUtil.FrameWorld(clump.Frames, parent) : Matrix4x4.Identity;
                byte[]? anim = data.LoadAnimation(id, 0, out _);
                if (anim == null) continue;
                var clip = Pal4Animation.Read(anim);
                if (clip.Duration <= 0f || clip.Tracks.Count == 0) continue;
                guides[id] = new ButterflyGuide(clip, parentWorld,
                    Pal5DffUtil.Vector(clump.Frames[0].Position));
            }
            catch (InvalidDataException error)
            {
                warn?.Invoke($"[pal5] butterfly path {id}: {error.Message}");
            }
        }

        // Sample the flap loop once per model; instances only add their own
        // path offset and placement each frame.
        var sampled = new Dictionary<uint, Vector3[][][]>();
        foreach (var (id, asset) in assets)
        {
            var sections = asset.Model.Sections;
            var frames = new Vector3[sections.Count][][];
            for (int section = 0; section < sections.Count; section++)
                frames[section] = new Vector3[ButterflyFlapFrames][];
            for (int frame = 0; frame < ButterflyFlapFrames; frame++)
            {
                float time = asset.Clip.Duration * frame / ButterflyFlapFrames;
                asset.Model.SamplePositions(asset.Clip, time);
                for (int section = 0; section < sections.Count; section++)
                    frames[section][frame] = (Vector3[])sections[section].Positions.Clone();
            }
            sampled[id] = frames;
        }

        var groups = new List<Pal5ButterflyGroup>();
        foreach (var (id, asset) in assets)
        {
            for (int section = 0; section < asset.Model.Sections.Count; section++)
            {
                var source = asset.Model.Sections[section];
                if (source.Triangles.Length == 0 || source.Positions.Length == 0) continue;
                groups.Add(new Pal5ButterflyGroup
                {
                    AssetId = id, Section = section, Path = asset.Path, Source = source,
                    _frames = sampled[id][section], _duration = MathF.Max(asset.Clip.Duration, 0.0001f)
                });
            }
        }

        // Fill the per-instance transform data before sizing the meshes.
        foreach (var (node, flapId, guideId, isPath) in nodes)
        {
            if (!assets.TryGetValue(flapId, out var asset)) continue;
            Matrix4x4 placement;
            ButterflyInstance instance = default;
            if (isPath && guides.TryGetValue(guideId, out var guide))
            {
                placement = Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, guide.Root);
                instance.Path = guide.Clip;
                instance.PathParent = guide.Parent;
                instance.PathClock = ButterflyPhase(node.Position, 0.31f) * guide.Clip.Duration;
            }
            else
            {
                placement = Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, asset.Root);
            }
            instance.Placement = placement;
            instance.FlapClock = ButterflyPhase(node.Position, 1.73f) * asset.Clip.Duration;
            foreach (var group in groups)
                if (group.AssetId == flapId) group._instances.Add(instance);
        }

        return groups;
    }
}
