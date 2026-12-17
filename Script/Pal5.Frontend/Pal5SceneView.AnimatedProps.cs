namespace ManagedSharpDemo;

using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

// Skinned scene props (banners, willows, lotus) carry a companion ANM and
// have no single rigid bone for the rotor path. The static builder used to
// bake their bind pose, freezing e.g. the Kuangfengzhai flags. Playback is
// CPU-sampled into one deforming mesh per section, like the butterflies.
internal sealed partial class Pal5SceneView
{
    private sealed class AnimatedPropSet
    {
        public AnimatedPropSet(AnimatedProp source) => Source = source;
        public AnimatedProp Source { get; }
        public List<Matrix4x4> Placements { get; } = new();
        public List<AnimatedPropGroup> Groups { get; } = new();
    }

    private sealed class AnimatedPropGroup
    {
        public UMeshComponent Mesh = null!;
        public int Section;
        public int VertexCount;
        public int[] Triangles = [];
        public FVector[] Scratch = [];
    }

    private readonly List<AnimatedPropSet> _animatedProps = new();

    private void BuildAnimatedProps(Pal5GameData data)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.AnimatedProps");
        ClearAnimatedProps();
        if (_titleBuild || _buildNodes.Count == 0) return;

        var sets = new Dictionary<uint, AnimatedPropSet>();
        foreach (Pal5Node node in _buildNodes)
        {
            if (!_models.TryGetValue(node.AssetId, out StaticModel? model) ||
                model?.AnimatedProp is not { } source) continue;
            if (!sets.TryGetValue(node.AssetId, out AnimatedPropSet? set))
            {
                set = new AnimatedPropSet(source);
                sets.Add(node.AssetId, set);
            }
            set.Placements.Add(Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, source.Root));
        }
        if (sets.Count == 0) return;

        foreach (var (assetId, set) in sets)
        {
            Pal5AssetItem? item = data.FindAsset(assetId);
            if (item == null || set.Placements.Count == 0) continue;
            Pal5ActorModel model = set.Source.Model;
            int count = set.Placements.Count;
            // Ensure section positions and normals match the first rendered pose.
            model.Sample(set.Source.Clip, 0f);
            for (int sectionIndex = 0; sectionIndex < model.Sections.Count; sectionIndex++)
            {
                Pal5ActorSection section = model.Sections[sectionIndex];
                // Some props (e.g. BuildingP5W statues) animate only through
                // rigid attachment frames and have no skin extension.
                if (section.Triangles.Length == 0 || section.Positions.Length == 0) continue;
                var group = new AnimatedPropGroup
                {
                    Section = sectionIndex,
                    VertexCount = section.Positions.Length,
                    Triangles = (int[])section.Triangles.Clone(),
                };
                group.Scratch = new FVector[group.VertexCount * count];
                FillAnimatedPropGroup(set, group);

                int[] indices = new int[group.Triangles.Length * count];
                for (int instance = 0; instance < count; instance++)
                {
                    bool mirrored = set.Placements[instance].GetDeterminant() < 0f;
                    int triangleBase = instance * group.Triangles.Length;
                    for (int index = 0; index < group.Triangles.Length; index += 3)
                    {
                        int a = group.Triangles[index];
                        int b = group.Triangles[index + 1];
                        int c = group.Triangles[index + 2];
                        if (mirrored) (b, c) = (c, b);
                        indices[triangleBase + index] = instance * group.VertexCount + a;
                        indices[triangleBase + index + 1] = instance * group.VertexCount + b;
                        indices[triangleBase + index + 2] = instance * group.VertexCount + c;
                    }
                }

                var normals = new FVector[group.VertexCount * count];
                var uv = new List<FVector2D>(group.VertexCount * count);
                List<FVector2D> sectionUv = section.Uv
                    .Select(pair => new FVector2D(pair.X, pair.Y)).ToList();
                for (int instance = 0; instance < count; instance++)
                {
                    Matrix4x4 placement = set.Placements[instance];
                    for (int vertex = 0; vertex < group.VertexCount; vertex++)
                    {
                        Vector3 normal = Vector3.TransformNormal(section.Normals[vertex], placement);
                        if (normal.LengthSquared() > 1e-8f) normal = Vector3.Normalize(normal);
                        normals[instance * group.VertexCount + vertex] =
                            Pal5ToUnreal(normal.X, normal.Y, normal.Z);
                    }
                    uv.AddRange(sectionUv);
                }

                var material = Material(data, item.NormalizedPath, new Pal5StaticSection
                {
                    Material = section.Material,
                    NormalMap = section.Surface.NormalMap,
                }).Material;
                var mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, group.Scratch, indices,
                    normals, uv, material);
                if (mesh == null)
                {
                    UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                        $"[pal5] animated prop mesh {assetId} section {sectionIndex} failed");
                    continue;
                }
                mesh.CastShadow = true;
                group.Mesh = mesh;
                set.Groups.Add(group);
            }
            if (set.Groups.Count == 0) continue;
            _animatedProps.Add(set);
            UnrealSharp.Log.UnrealLogger.Log("Pal5",
                $"[pal5] animated prop {assetId} {item.NormalizedPath}: instances={count} sections={set.Groups.Count}");
        }
    }

    private static void SampleAnimatedProp(AnimatedPropSet set, float time)
    {
        Pal4Animation clip = set.Source.Clip;
        float duration = clip.Duration;
        float t = time * set.Source.Speed;
        if (duration > 0f)
        {
            if (set.Source.Loop)
            {
                t %= duration;
                if (t < 0f) t += duration;
            }
            else t = Math.Clamp(t, 0f, duration);
        }
        else t = 0f;
        set.Source.Model.SamplePositions(clip, t);
    }

    private void FillAnimatedPropGroup(AnimatedPropSet set, AnimatedPropGroup group)
    {
        Vector3[] positions = set.Source.Model.Sections[group.Section].Positions;
        int slot = 0;
        foreach (Matrix4x4 placement in set.Placements)
        {
            for (int v = 0; v < positions.Length; v++)
            {
                Vector3 world = Vector3.Transform(positions[v], placement);
                group.Scratch[slot++] = Pal5ToUnreal(world.X, world.Y, world.Z);
            }
        }
    }

    private void UpdateAnimatedProps(float time)
    {
        if (_animatedProps.Count == 0) return;
        foreach (AnimatedPropSet set in _animatedProps)
        {
            SampleAnimatedProp(set, time);
            foreach (AnimatedPropGroup group in set.Groups)
            {
                if (group.Mesh == null || !group.Mesh.IsValid()) continue;
                FillAnimatedPropGroup(set, group);
                URuntimeStaticMeshLibrary.UpdateDeformingMesh(group.Mesh, group.Scratch);
            }
        }
    }

    private void ClearAnimatedProps()
    {
        foreach (AnimatedPropSet set in _animatedProps)
        {
            foreach (AnimatedPropGroup group in set.Groups)
                if (group.Mesh != null && group.Mesh.IsValid()) group.Mesh.DestroyComponent(_owner);
            set.Groups.Clear();
            set.Placements.Clear();
        }
        _animatedProps.Clear();
    }
}
