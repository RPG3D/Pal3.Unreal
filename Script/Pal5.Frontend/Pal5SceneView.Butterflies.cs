namespace ManagedSharpDemo;

using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

// Retail animates the Cangmu-shan butterflies with the PRT particle system:
// the bare EX_hudie0N nodes flap in place, and the invisible *_path guide
// rigs carry a 30/60 s ANM whose root translation is one butterfly's flight
// loop. The static scene path froze both at their bind pose, so playback is
// CPU-sampled here. All butterflies of one model share a single deforming
// mesh, which keeps the added draw calls to one per model instead of one per
// NOD instance.
internal sealed partial class Pal5SceneView
{
    private const int ButterflyFlapFrames = 24;
    private const string ButterflyFolder = "Effect/LHuiling/EX_hudie";

    private readonly List<ButterflyGroup> _butterflies = new();
    // Raw probe points are stored per frame; formatting only happens when the
    // diagnostic command reads them.
    private Vector3 _butterflyProbe;
    private FVector _butterflyFlapProbe;
    private bool _hasButterflyProbe;
    private bool _hasButterflyFlapProbe;

    public string ButterflyStats
    {
        get
        {
            if (_butterflies.Count == 0) return "groups=0 butterflies=0";
            int drawn = 0, paths = 0;
            foreach (var group in _butterflies)
            {
                drawn += group.Instances.Count;
                foreach (var instance in group.Instances)
                    if (instance.Path != null) paths++;
            }
            string probe = _hasButterflyProbe
                ? $"{_butterflyProbe.X:0.0},{_butterflyProbe.Y:0.0},{_butterflyProbe.Z:0.0}" : "none";
            string flap = _hasButterflyFlapProbe
                ? $"{_butterflyFlapProbe.X:0.0},{_butterflyFlapProbe.Y:0.0},{_butterflyFlapProbe.Z:0.0}" : "none";
            return $"groups={_butterflies.Count} butterflies={drawn} path={paths} probe={probe} flap={flap}";
        }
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

    private sealed class ButterflyGroup
    {
        public UMeshComponent Mesh = null!;
        public Vector3[][] Frames = [];  // [flap frame][vertex], model root space
        public float Duration;
        public int VertexCount;
        public int[] Triangles = [];
        public FVector[] Normals = [];
        public List<FVector2D> Uv = new();
        public FVector[] Scratch = [];
        public List<ButterflyInstance> Instances = new();
    }

    private struct ButterflyInstance
    {
        public Matrix4x4 Placement;
        public Pal4Animation? Path;
        public Matrix4x4 PathParent;
        public float PathDuration;
        public float PathClock;
        public float FlapClock;
    }

    /// <summary>The flap model a hudie asset drives, or null for other models.</summary>
    private static string? ButterflyFlapPath(string path)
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

    private void BuildButterflies(Pal5GameData data)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Butterflies");
        ClearButterflies();
        if (_titleBuild || _buildNodes.Count == 0) return;

        // Resolve every hudie node against its flap model. The *_path guides
        // reuse the same numbered model (EX_hudie01_path -> EX_hudie01).
        var byPath = new Dictionary<string, Pal5AssetItem>(StringComparer.OrdinalIgnoreCase);
        var nodes = new List<(Pal5Node Node, uint FlapId, uint GuideId, bool IsPath)>();
        foreach (var node in _buildNodes)
        {
            string path = data.FindAsset(node.AssetId)?.NormalizedPath ?? string.Empty;
            string? flapPath = ButterflyFlapPath(path);
            if (flapPath == null) continue;
            if (byPath.Count == 0)
                foreach (var item in data.RoleIndex.Items.Values)
                    byPath.TryAdd(item.NormalizedPath, item);
            if (!byPath.TryGetValue(flapPath, out var flap)) continue;
            bool isPath = path.Contains("_path", StringComparison.OrdinalIgnoreCase);
            nodes.Add((node, flap.Id, node.AssetId, isPath));
        }
        if (nodes.Count == 0) return;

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
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] butterfly {id}: {error.Message}");
            }
        }
        if (assets.Count == 0) return;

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
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] butterfly path {id}: {error.Message}");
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

        var groups = new Dictionary<(uint Id, int Section), ButterflyGroup>();
        var materials = new Dictionary<(uint Id, int Section), UMaterialInterface>();
        foreach (var (id, asset) in assets)
        {
            for (int section = 0; section < asset.Model.Sections.Count; section++)
            {
                Pal5ActorSection source = asset.Model.Sections[section];
                if (source.Triangles.Length == 0 || source.Positions.Length == 0) continue;
                var group = new ButterflyGroup
                {
                    Frames = sampled[id][section],
                    Duration = asset.Clip.Duration,
                    VertexCount = source.Positions.Length,
                    Triangles = (int[])source.Triangles.Clone(),
                    Normals = source.Normals.Select(normal => Pal5ToUnreal(normal.X, normal.Y, normal.Z)).ToArray(),
                    Uv = source.Uv.Select(pair => new FVector2D(pair.X, pair.Y)).ToList(),
                };
                groups[(id, section)] = group;
                _butterflies.Add(group);
                materials[(id, section)] = Material(data, asset.Path, new StaticSection
                {
                    Material = source.Material,
                    NormalMap = source.Surface.NormalMap,
                }).Material;
            }
        }
        if (groups.Count == 0) return;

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
                instance.PathDuration = guide.Clip.Duration;
                instance.PathClock = ButterflyPhase(node.Position, 0.31f) * guide.Clip.Duration;
            }
            else
            {
                placement = Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, asset.Root);
            }
            instance.Placement = placement;
            instance.FlapClock = ButterflyPhase(node.Position, 1.73f) * asset.Clip.Duration;
            foreach (var (key, group) in groups)
                if (key.Id == flapId) group.Instances.Add(instance);
        }

        foreach (var ((id, section), group) in groups)
        {
            int count = group.Instances.Count;
            if (count == 0) continue;
            group.Scratch = new FVector[group.VertexCount * count];
            FillButterfly(group, 0f);
            int[] indices = new int[group.Triangles.Length * count];
            for (int instance = 0; instance < count; instance++)
            for (int index = 0; index < group.Triangles.Length; index++)
                indices[instance * group.Triangles.Length + index] =
                    instance * group.VertexCount + group.Triangles[index];
            // The deforming builder requires normals and UVs to span the
            // full vertex buffer, so repeat them for every instance copy.
            var normals = new FVector[group.VertexCount * count];
            var uv = new List<FVector2D>(group.VertexCount * count);
            for (int instance = 0; instance < count; instance++)
            {
                Array.Copy(group.Normals, 0, normals, instance * group.VertexCount, group.VertexCount);
                uv.AddRange(group.Uv);
            }
            var mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, group.Scratch, indices,
                normals, uv, materials[(id, section)]);
            if (mesh == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] butterfly mesh {id} section {section} failed");
                continue;
            }
            mesh.CastShadow = false;
            group.Mesh = mesh;
        }

        int placed = _butterflies.Sum(group => group.Instances.Count);
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] butterflies: groups={_butterflies.Count} instances={placed} " +
            $"pathGuides={nodes.Count(node => node.IsPath && guides.ContainsKey(node.GuideId))}");
    }

    private void FillButterfly(ButterflyGroup group, float time)
    {
        int slot = 0;
        int frames = group.Frames.Length;
        float duration = MathF.Max(group.Duration, 0.0001f);
        foreach (var instance in group.Instances)
        {
            float flap = time + instance.FlapClock;
            int flapFrame = (int)(flap / duration * frames) % frames;
            if (flapFrame < 0) flapFrame += frames;
            Vector3 offset = Vector3.Zero;
            if (instance.Path != null && instance.PathDuration > 0f)
            {
                float pathTime = (time + instance.PathClock) % instance.PathDuration;
                if (pathTime < 0f) pathTime += instance.PathDuration;
                offset = Vector3.Transform(instance.Path.Sample(0, pathTime).Translation, instance.PathParent);
                _butterflyProbe = Vector3.Transform(offset, instance.Placement);
                _hasButterflyProbe = true;
            }
            var frame = group.Frames[flapFrame];
            for (int vertex = 0; vertex < frame.Length; vertex++)
            {
                Vector3 world = Vector3.Transform(frame[vertex] + offset, instance.Placement);
                group.Scratch[slot++] = Pal5ToUnreal(world.X, world.Y, world.Z);
            }
        }
    }

    private void UpdateButterflies(float time)
    {
        foreach (var group in _butterflies)
        {
            if (group.Instances.Count == 0 || !group.Mesh.IsValid()) continue;
            FillButterfly(group, time);
            URuntimeStaticMeshLibrary.UpdateDeformingMesh(group.Mesh, group.Scratch);
            if (group.Scratch.Length != 0)
            {
                _butterflyFlapProbe = group.Scratch[0];
                _hasButterflyFlapProbe = true;
            }
        }
    }

    private void ClearButterflies()
    {
        foreach (var group in _butterflies)
        {
            if (group.Mesh != null && group.Mesh.IsValid()) group.Mesh.DestroyComponent(_owner);
            group.Instances.Clear();
        }
        _butterflies.Clear();
        _hasButterflyProbe = false;
        _hasButterflyFlapProbe = false;
    }
}
