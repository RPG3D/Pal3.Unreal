namespace ManagedSharpDemo;

using System.Diagnostics;
using System.Numerics;
using Pal.SceneRuntime;
using Pal5.Core.Formats;
using Pal5.Core.Game;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeAssets;

internal sealed partial class Pal5SceneView
{
    // UV2 contains a function of the transformed normal. Bake the linear part
    // once per variant so instancing never changes a model's lighting.
    private readonly record struct MeshKey(uint Asset, Vector3 Scale, Vector3 Rotation);
    private readonly Dictionary<MeshKey, List<Vector3>> _placements = new();
    private readonly List<UStaticMeshComponent> _staticComponents = new();
    private int _staticMeshes, _instanceGroups, _instances, _meshFallbacks;

    public string StaticMeshStats =>
        $"staticMeshes={_staticMeshes} single={_staticComponents.Count - _instanceGroups} " +
        $"ismGroups={_instanceGroups} instances={_instances} meshFallbacks={_meshFallbacks}";

    public string CheckStaticMeshes()
    {
        var meshes = new HashSet<UStaticMesh>();
        int invalid = 0, groups = 0, instances = 0, slots = 0;
        foreach (var component in _staticComponents)
        {
            if (!component.IsValid() || component.StaticMesh is not { } mesh || !mesh.IsValid())
            {
                invalid++;
                continue;
            }
            meshes.Add(mesh);
            int count = component.NumMaterials;
            if (count == 0) invalid++;
            for (int i = 0; i < count; ++i)
            {
                if (component.GetMaterial(i) is not { } material || !material.IsValid()) invalid++;
                slots++;
            }
            if (component is UInstancedStaticMeshComponent ism)
            {
                groups++;
                instances += ism.InstanceCount;
            }
        }
        bool valid = meshes.Count > 0 && invalid == 0 && meshes.Count == _staticMeshes &&
                     groups == _instanceGroups && instances == _instances;
        return $"{StaticMeshStats} liveMeshes={meshes.Count} liveSlots={slots} invalid={invalid} valid={valid}";
    }

    private void GroupStaticPlacements()
    {
        foreach (var node in _buildNodes)
        {
            var key = new MeshKey(node.AssetId, node.Scale, node.RotationDegrees);
            if (!_placements.TryGetValue(key, out var points)) _placements.Add(key, points = new());
            points.Add(node.Position);
        }
    }

    private bool TryPlaceStatic(Pal5GameData data, Pal5Node node, string path, StaticModel model)
    {
        var key = new MeshKey(node.AssetId, node.Scale, node.RotationDegrees);
        if (!_placements.TryGetValue(key, out var placements)) return false;
        if (placements.Count == 0) return true; // Placed with the first occurrence.

        // Never split a model that mixes transparent, moving or leaf-card
        // sections. The original path maintains their ordering and pivots.
        if (model.Cards.Count != 0 || model.Spray.Count != 0 || model.Rotor != null || model.AnimatedProp != null ||
            model.Sections.Count == 0 || path.StartsWith("Effect/", StringComparison.OrdinalIgnoreCase) ||
            model.Sections.Any(s => s.BeamFrame != null || s.Flow != null || s.ScanUv.Length != 0 ||
                s.Tint.Length != 0 || s.Triangles.Length == 0))
        {
            _placements.Remove(key);
            return false;
        }

        var materials = new UMaterialInterface[model.Sections.Count];
        for (int i = 0; i < materials.Length; ++i)
        {
            var choice = Material(data, path, model.Sections[i]);
            if (!choice.Opaque || choice.Scroll)
            {
                _placements.Remove(key);
                return false;
            }
            materials[i] = choice.Material;
        }

        int before = _staticComponents.Count;
        bool placed = false;
        try
        {
            placed = BuildAndPlace(model, key, placements, materials);
            if (!placed) return false;
            for (int i = before; i < _staticComponents.Count; i++) _objectMeshes.Add(_staticComponents[i]);
            _objectSections += placements.Count * materials.Length;
            placements.Clear();
            return true;
        }
        finally
        {
            if (!placed)
            {
                // Roll back the entire group if any cell failed. Subsequent
                // occurrences then follow the ordered tile batching path.
                DestroyStaticComponents(before);
                _placements.Remove(key);
                _meshFallbacks++;
                UnrealSharp.Log.UnrealLogger.LogWarning("Pal5", $"[pal5] static mesh fallback {node.AssetId} {path}");
            }
        }
    }

    private bool BuildAndPlace(StaticModel model, MeshKey key, List<Vector3> placements, UMaterialInterface[] materials)
    {
        using var measure = Pal5LoadProfile.Measure("Pal5.Load.SharedMesh");
        var transform = Pal5DffUtil.NodeMatrix(Vector3.Zero, key.Scale, key.Rotation, model.Root);
        bool reverse = transform.GetDeterminant() < 0;
        var positions = new List<FVector>();
        var normals = new List<FVector>();
        var uv = new List<FVector2D>();
        var lighting = new List<FVector2D>();
        var indices = new List<int>();
        var counts = new int[materials.Length];
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);

        for (int slot = 0; slot < model.Sections.Count; slot++)
        {
            var source = model.Sections[slot];
            int offset = positions.Count;
            for (int i = 0; i < source.Positions.Length; i++)
            {
                Vector3 p = Vector3.Transform(source.Positions[i], transform);
                Vector3 n = Vector3.TransformNormal(source.Normals[i], transform);
                if (n.LengthSquared() > 1e-8f) n = Vector3.Normalize(n);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
                positions.Add(Pal5ToUnreal(p.X, p.Y, p.Z));
                normals.Add(Pal5ToUnreal(n.X, n.Y, n.Z));
                uv.Add(new FVector2D(source.Uv[i].X, source.Uv[i].Y));
                lighting.Add(LightTerms(n));
            }
            counts[slot] = source.Triangles.Length;
            if (counts[slot] % 3 != 0) return false;
            for (int t = 0; t < counts[slot]; t += 3)
            {
                indices.Add(offset + source.Triangles[t]);
                indices.Add(offset + source.Triangles[t + (reverse ? 2 : 1)]);
                indices.Add(offset + source.Triangles[t + (reverse ? 1 : 2)]);
            }
        }
        var tangents = BuildTangents(positions, normals, uv, indices);
        var center = (min + max) * 0.5f;
        var cells = new Dictionary<CellCoord, List<FTransform>>();
        foreach (var p in placements)
        {
            var cell = CellCoord.At(center.X + p.X, center.Z + p.Z, TileSize);
            if (!cells.TryGetValue(cell, out var transforms)) cells.Add(cell, transforms = new());
            transforms.Add(new FTransform(FQuat.Identity, Pal5ToUnreal(p.X, p.Y, p.Z)));
        }

        long submit = Stopwatch.GetTimestamp();
        var mesh = URuntimeStaticMeshLibrary.BuildStaticMesh(positions, indices, normals, tangents,
            uv, Array.Empty<FVector2D>(), lighting, Array.Empty<FVector2D>(), Array.Empty<FColor>(), counts, materials);
        if (mesh == null) return false;
        int groups = 0, instances = 0;
        foreach (var transforms in cells.Values)
        {
            var component = URuntimeStaticMeshLibrary.AttachStaticMesh(_owner, mesh, transforms, true);
            if (component == null) return false;
            _staticComponents.Add(component);
            if (component is UInstancedStaticMeshComponent ism)
            {
                groups++;
                instances += ism.InstanceCount;
            }
        }
        _stats.Submitted(submit, positions.Count, indices.Count, placements.Count);
        _staticMeshes++;
        _instanceGroups += groups;
        _instances += instances;
        return true;
    }

    private void DestroyStaticComponents(int first)
    {
        for (int i = _staticComponents.Count - 1; i >= first; i--)
        {
            var component = _staticComponents[i];
            if (component.IsValid()) component.DestroyComponent(component.Owner);
            _staticComponents.RemoveAt(i);
        }
    }

    private void ClearStaticMeshes()
    {
        DestroyStaticComponents(0);
        _placements.Clear();
        _staticMeshes = _instanceGroups = _instances = _meshFallbacks = 0;
    }
}
