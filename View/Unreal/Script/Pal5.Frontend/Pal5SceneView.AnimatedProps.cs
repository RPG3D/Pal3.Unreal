using Pal5.Rendering;
namespace ManagedPalUnreal;

using System.Diagnostics;
using System.Numerics;
using Pal4.Core.Formats;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;
using UnrealSharp.RuntimeSkinRenderer;

// Skinned scene props (banners, willows, lotus, boats) carry a companion ANM
// and have no single rigid bone for the rotor path. The static builder used to
// bake their bind pose, freezing e.g. the Kuangfengzhai flags. GPU skinning uses
// the same runtime skin asset as characters; CPU sampling remains the fallback
// when a device has no compute path or a model exceeds the skin budget.
internal sealed partial class Pal5SceneView
{
    private sealed class AnimatedPropSet(AnimatedPropModel source, uint assetId, string assetPath, int actionId)
    {
        public AnimatedPropModel Source { get; } = source;
        public uint AssetId { get; } = assetId;
        public string AssetPath { get; } = assetPath;
        public int ActionId { get; } = actionId;
        public List<Matrix4x4> Placements { get; } = new();
        public List<AnimatedPropGroup> Groups { get; } = new();
        public List<URuntimeSkinComponent> GpuComponents { get; } = new();
        public Pal5SkinCache.PlacementJob? SkinJob;
        public int ClipId = -1;
        public bool Resolved;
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
    private long _animatedPropsWaitStart;
    private int _animatedPropsGpu;
    private int _animatedPropsCpu;
    public string AnimatedPropStats => $"animatedProps={_animatedProps.Count} gpu={_animatedPropsGpu} cpu={_animatedPropsCpu}";

    private void BuildAnimatedProps(Pal5GameData data)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.AnimatedProps");
        ClearAnimatedProps();
        _animatedPropsWaitStart = Stopwatch.GetTimestamp();
        if (_titleBuild || _buildNodes.Count == 0) return;

        var sets = new Dictionary<uint, AnimatedPropSet>();
        foreach (Pal5Node node in _buildNodes)
        {
            if (!_models.TryGetValue(node.AssetId, out StaticModel? model) ||
                model?.AnimatedProp is not { } source) continue;
            if (!sets.TryGetValue(node.AssetId, out AnimatedPropSet? set))
            {
                Pal5AssetItem? item = data.FindAsset(node.AssetId);
                if (item == null || item.PropAnimationPath is not { } path) continue;
                set = new AnimatedPropSet(source, node.AssetId, item.NormalizedPath,
                    PropActionId(data, node.AssetId, path));
                sets.Add(node.AssetId, set);
            }
            set.Placements.Add(Pal5DffUtil.NodeMatrix(node.Position, node.Scale, node.RotationDegrees, source.Root));
        }
        if (sets.Count == 0) return;

        foreach (var (assetId, set) in sets)
        {
            if (set.Placements.Count == 0) continue;
            _animatedProps.Add(set);
            bool gpu = Skins is { Enabled: true } && set.ActionId >= 0 && CanUseGpuAnimatedProp(data, set);
            if (gpu)
            {
                set.SkinJob = Skins!.BeginPlacements(data, set.Source.Model, assetId,
                    new[] { set.ActionId }, set.Placements);
                gpu = set.SkinJob != null;
            }
            if (gpu) continue;
            BuildCpuAnimatedProp(data, set);
            set.Resolved = true;
        }
    }

    /// <summary>GPU path requires one material per section and no scrolling water material.</summary>
    private bool CanUseGpuAnimatedProp(Pal5GameData data, AnimatedPropSet set)
    {
        foreach (Pal5ActorSection section in set.Source.Model.Sections)
        {
            if (section.Surface.SoftEdge) return false;
            var choice = Material(data, set.AssetPath, new Pal5StaticSection
            {
                Material = section.Material,
                NormalMap = section.Surface.NormalMap,
            });
            if (choice.Scroll) return false;
        }
        return set.Source.Model.Sections.Count > 0;
    }

    private static int PropActionId(Pal5GameData data, uint assetId, string path)
    {
        string normalized = path.Replace('\\', '/');
        foreach (var (key, binding) in data.RoleIndex.Animations)
            if (key.ModelId == assetId &&
                binding.Path.Replace('\\', '/').Equals(normalized, StringComparison.OrdinalIgnoreCase))
                return key.AnimationId;
        return -1;
    }

    /// <summary>
    /// Waits for scene prop skin jobs. The loading cover stays up until every
    /// prop either has its GPU skin components or the CPU fallback.
    /// </summary>
    private bool FinishAnimatedProps()
    {
        if (_animatedProps.Count == 0) return true;
        bool waiting = false;
        bool timedOut = Stopwatch.GetElapsedTime(_animatedPropsWaitStart).TotalSeconds > 8.0;
        foreach (AnimatedPropSet set in _animatedProps)
        {
            if (set.Resolved) continue;
            if (set.SkinJob is { } job)
            {
                if (!timedOut && job.Work is { IsCompleted: false })
                {
                    waiting = true;
                    continue;
                }
                IReadOnlyList<Pal5SkinCache.Skin>? skins = null;
                if (Skins != null && job.Work is { IsCompleted: true })
                    skins = Skins.FinishPlacements(job, set.AssetId);
                set.SkinJob = null;
                if (skins != null && TryBuildGpuAnimatedProp(set, skins))
                {
                    set.Resolved = true;
                    continue;
                }
                if (skins != null && Skins != null)
                    foreach (Pal5SkinCache.Skin skin in skins) Skins.Release(skin);
            }
            BuildCpuAnimatedProp(_buildData!, set);
            set.Resolved = true;
        }
        return !waiting && _animatedProps.All(set => set.Resolved);
    }

    private void BuildCpuAnimatedProp(Pal5GameData data, AnimatedPropSet set)
    {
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

            var material = Material(data, set.AssetPath, new Pal5StaticSection
            {
                Material = section.Material,
                NormalMap = section.Surface.NormalMap,
            }).Material;
            var mesh = URuntimeStaticMeshLibrary.AttachDeformingMesh(_owner, group.Scratch, indices,
                normals, uv, material);
            if (mesh == null)
            {
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                    $"[pal5] animated prop mesh {set.AssetId} section {sectionIndex} failed");
                continue;
            }
            mesh.CastShadow = true;
            group.Mesh = mesh;
            set.Groups.Add(group);
        }
        if (set.Groups.Count == 0) return;
        _animatedPropsCpu++;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] animated prop {set.AssetId} {set.AssetPath}: instances={count} sections={set.Groups.Count} gpu=0");
    }

    private bool TryBuildGpuAnimatedProp(AnimatedPropSet set, IReadOnlyList<Pal5SkinCache.Skin> skins)
    {
        if (_buildData == null || skins.Count == 0) return false;
        Pal5ActorModel model = set.Source.Model;
        var materials = new List<UMaterialInterface>(model.Sections.Count);
        foreach (Pal5ActorSection section in model.Sections)
        {
            if (section.Surface.SoftEdge) return false;
            var choice = Material(_buildData, set.AssetPath, new Pal5StaticSection
            {
                Material = section.Material,
                NormalMap = section.Surface.NormalMap,
            });
            if (choice.Scroll) return false;
            materials.Add(choice.Material);
        }
        if (materials.Count == 0) return false;

        int clipId = -1;
        foreach (Pal5SkinCache.Skin skin in skins)
        {
            if (!skin.Clips.TryGetValue(set.ActionId, out int id)) return false;
            if (clipId < 0) clipId = id;
            else if (clipId != id) return false;
        }

        var components = new List<URuntimeSkinComponent>(skins.Count);
        try
        {
            foreach (Pal5SkinCache.Skin skin in skins)
            {
                URuntimeSkinComponent? component = _owner.AddComponentByClass<URuntimeSkinComponent>(false, new FTransform());
                if (component == null) throw new InvalidOperationException("cannot add skin component");
                components.Add(component);
                component.CastShadow = true;
                if (!component.BindSkin(skin.Asset, materials, materials.Count))
                    throw new InvalidOperationException("BindSkin failed");
            }
        }
        catch (Exception error)
        {
            foreach (URuntimeSkinComponent component in components)
                if (component.IsValid()) component.DestroyComponent(_owner);
            UnrealSharp.Log.UnrealLogger.LogWarning("Pal5",
                $"[pal5] animated prop {set.AssetId} gpu failed: {error.Message}");
            return false;
        }

        set.GpuComponents.AddRange(components);
        set.ClipId = clipId;
        foreach (URuntimeSkinComponent component in components)
            component.SetSkinPose(clipId, 0f, true);
        _animatedPropsGpu++;
        UnrealSharp.Log.UnrealLogger.Log("Pal5",
            $"[pal5] animated prop {set.AssetId} {set.AssetPath}: instances={set.Placements.Count} chunks={skins.Count} sections={materials.Count} gpu=1");
        return true;
    }

    private static float AnimatedPropTime(AnimatedPropModel source, float time)
    {
        Pal4Animation clip = source.Clip;
        float duration = clip.Duration;
        float t = time * source.Speed;
        if (duration > 0f)
        {
            if (source.Loop)
            {
                t %= duration;
                if (t < 0f) t += duration;
            }
            else t = Math.Clamp(t, 0f, duration);
        }
        else t = 0f;
        return t;
    }

    private static void SampleAnimatedProp(AnimatedPropSet set, float time)
    {
        set.Source.Model.SamplePositions(set.Source.Clip, AnimatedPropTime(set.Source, time));
    }

    private static void FillAnimatedPropGroup(AnimatedPropSet set, AnimatedPropGroup group)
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
            if (set.GpuComponents.Count != 0)
            {
                float t = AnimatedPropTime(set.Source, time);
                foreach (URuntimeSkinComponent component in set.GpuComponents)
                    if (component.IsValid()) component.SetSkinPose(set.ClipId, t, true);
                continue;
            }
            if (set.Groups.Count == 0) continue;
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
            foreach (URuntimeSkinComponent component in set.GpuComponents)
                if (component.IsValid()) component.DestroyComponent(_owner);
            set.Groups.Clear();
            set.GpuComponents.Clear();
            set.Placements.Clear();
        }
        _animatedProps.Clear();
        _animatedPropsGpu = 0;
        _animatedPropsCpu = 0;
    }
}
