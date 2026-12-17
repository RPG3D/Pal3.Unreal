namespace ManagedSharpDemo;

using System.Numerics;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

// Each group uses one deforming mesh, irrespective of its number of placements.
internal sealed partial class Pal5SceneView
{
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
                drawn += group.Motion.Count;
                paths += group.Motion.GuideCount;
            }
            string probe = _hasButterflyProbe
                ? $"{_butterflyProbe.X:0.0},{_butterflyProbe.Y:0.0},{_butterflyProbe.Z:0.0}" : "none";
            string flap = _hasButterflyFlapProbe
                ? $"{_butterflyFlapProbe.X:0.0},{_butterflyFlapProbe.Y:0.0},{_butterflyFlapProbe.Z:0.0}" : "none";
            return $"groups={_butterflies.Count} butterflies={drawn} path={paths} probe={probe} flap={flap}";
        }
    }

    private sealed class ButterflyGroup(Pal5ButterflyGroup motion)
    {
        public Pal5ButterflyGroup Motion { get; } = motion;
        public FVector[] Scratch { get; } = new FVector[motion.Source.Positions.Length * motion.Count];
        public UMeshComponent Mesh = null!;
    }

    private void BuildButterflies(Pal5GameData data)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.Butterflies");
        ClearButterflies();
        if (_titleBuild || _buildNodes.Count == 0) return;
        foreach (var motion in Pal5ButterflyGroup.Build(data, _buildNodes,
                     warning => UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", warning)))
        {
            if (motion.Count == 0) continue;
            var group = new ButterflyGroup(motion);
            var source = motion.Source;
            var material = Material(data, motion.Path, new Pal5StaticSection
            {
                Material = source.Material,
                NormalMap = source.Surface.NormalMap,
            }).Material;
            FillButterfly(group, 0f);
            int[] indices = new int[source.Triangles.Length * motion.Count];
            var normals = new FVector[group.Scratch.Length];
            var uv = new List<FVector2D>(group.Scratch.Length);
            for (int instance = 0; instance < motion.Count; instance++)
            {
                int offset = instance * source.Positions.Length;
                for (int i = 0; i < source.Triangles.Length; i++)
                    indices[instance * source.Triangles.Length + i] = offset + source.Triangles[i];
                for (int i = 0; i < source.Normals.Length; i++)
                {
                    var n = source.Normals[i];
                    normals[offset + i] = Pal5ToUnreal(n.X, n.Y, n.Z);
                }
                foreach (var pair in source.Uv) uv.Add(new FVector2D(pair.X, pair.Y));
            }
            var mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, group.Scratch, indices, normals, uv, material);
            if (mesh == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    $"[pal5] butterfly mesh {motion.AssetId} section {motion.Section} failed");
                continue;
            }
            mesh.CastShadow = false;
            group.Mesh = mesh;
            _butterflies.Add(group);
        }
        if (_butterflies.Count > 0)
            UnrealSharp.Log.UnrealLogger.Log("Pal5", $"[pal5] butterflies: {ButterflyStats}");
    }

    private void FillButterfly(ButterflyGroup group, float time)
    {
        int slot = 0;
        for (int i = 0; i < group.Motion.Count; ++i)
        {
            var pose = group.Motion.Sample(i, time);
            if (pose.Guided)
            {
                _butterflyProbe = Vector3.Transform(pose.Offset, pose.Placement);
                _hasButterflyProbe = true;
            }
            for (int v = 0; v < pose.Vertices.Length; ++v)
            {
                var world = pose.WorldVertex(v);
                group.Scratch[slot++] = Pal5ToUnreal(world.X, world.Y, world.Z);
            }
        }
    }

    private void UpdateButterflies(float time)
    {
        foreach (var group in _butterflies)
        {
            if (!group.Mesh.IsValid()) continue;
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
        }
        _butterflies.Clear();
        _hasButterflyProbe = false;
        _hasButterflyFlapProbe = false;
    }
}
