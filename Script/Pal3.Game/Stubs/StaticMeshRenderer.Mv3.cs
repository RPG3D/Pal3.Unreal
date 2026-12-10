using System.Runtime.CompilerServices;
using Engine.Core.Abstraction;
using Engine.Core.Implementation;
using Engine.Extensions;
using global::Pal3.Core.DataReader.Mv3;
using global::Pal3.Game.Data;
using global::Pal3.Game.Rendering;
using UnityEngine;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;
using UnrealSharp.RuntimeSkinRenderer;

namespace Engine.Renderer;

public partial class StaticMeshRenderer
{
    // A resource can be shared by multiple actors playing the same cached clip.
    // Native references from the mesh components protect the asset during playback.
    private static readonly ConditionalWeakTable<Mv3Vert[], UMv3AnimationAsset> Mv3Assets = new();

    private UMv3MeshComponent? _mv3Component;
    private Mv3Mesh _mv3Mesh;
    private (int FrameA, int FrameB, float Alpha) _mv3Pose;

    internal unsafe bool TryRenderMv3(in Mv3Mesh mesh, MeshDataBuffer geometry, IMaterial[] materials)
    {
        if (_actor == null || !UMv3MeshComponent.SupportsGpuMv3() || mesh.FrameTicks.Length == 0 ||
            mesh.VertexIndices.Length == 0)
            return false;

        // Strictly ordered ticks starting at zero keep the original frame selection
        // and interpolation within the conservative render bounds.
        if (mesh.FrameTicks[0] != 0) return false;
        for (int i = 1; i < mesh.FrameTicks.Length; ++i)
        {
            if (mesh.FrameTicks[i] <= mesh.FrameTicks[i - 1]) return false;
        }

        if (!Mv3Assets.TryGetValue(mesh.FrameVertices, out var asset) || !asset.IsValid())
        {
            Mv3Assets.Remove(mesh.FrameVertices);
            asset = UObject.NewObject<UMv3AnimationAsset>();
            var triangles = new List<int>(geometry.TriangleBuffer.Length);
            for (int i = 0; i < geometry.TriangleBuffer.Length; i += 3)
            {
                triangles.Add(geometry.TriangleBuffer[i]);
                triangles.Add(geometry.TriangleBuffer[i + 2]);
                triangles.Add(geometry.TriangleBuffer[i + 1]);
            }

            var normals = new List<FVector>(geometry.NormalBuffer.Length);
            foreach (Vector3 normal in geometry.NormalBuffer)
                normals.Add(UnityUeConvert.ToUeDirection(normal));

            var uv = new List<FVector2D>(geometry.UvBuffer.Length);
            foreach (Vector2 texCoord in geometry.UvBuffer)
                uv.Add(new FVector2D(texCoord.x, texCoord.y));

            fixed (Mv3Vert* frames = mesh.FrameVertices)
            {
                if (!asset.UploadAnimation((long)frames, mesh.SourceVertexCount, mesh.FrameTicks.Length,
                        mesh.VertexIndices, triangles, normals, uv, 100f / UnityPrimitivesConvertor.GameBoxMv3UnitToUnityUnit))
                    return false;
            }
            Mv3Assets.Add(mesh.FrameVertices, asset);
        }

        var component = _actor.AddComponentByClass<UMv3MeshComponent>(false, new FTransform());
        var modelMaterial = materials is { Length: > 0 } ? materials[0] as UnityMaterial : null;
        UMaterialInterface? material = materials is { Length: > 0 } ? materials[0].NativeObject as UMaterialInterface : null;
        if (!component.BindAnimation(asset, material ?? GetDefaultMaterial(), modelMaterial?.FlipMainTextureV == true))
        {
            component.DestroyComponent(_actor);
            return false;
        }

        if (modelMaterial is { UsesMv3TextureCoordinates: true })
        {
            _mv3Material = modelMaterial;
            _onMeshBindingChanged = () =>
            {
                if (component.IsValid())
                    component.SetAnimationMaterial(modelMaterial.UeMaterial, modelMaterial.FlipMainTextureV);
            };
            _mv3Material.MeshBindingChanged += _onMeshBindingChanged;
        }

        _mv3Component = component;
        _mv3Mesh = mesh;
        _mv3Pose = default;
        _localBounds = null;
        ++RenderCalls;
        ++UploadCount;
        TotalVertices += mesh.VertexIndices.Length;
        TotalTriangles += geometry.TriangleBuffer.Length / 3;

        return true;
    }

    internal bool SetGpuMv3Pose(int frameA, int frameB, float alpha)
    {
        if (_mv3Component == null) return false;
        if (frameA == frameB) alpha = 0;
        if (_mv3Pose == (frameA, frameB, alpha)) return true;

        _mv3Pose = (frameA, frameB, alpha);
        _localBounds = null;
        _mv3Component.SetAnimationPose(frameA, frameB, alpha);
        return true;
    }

    internal static void SampleMv3Vertices(in Mv3Mesh mesh, int frameA, int frameB, float alpha, Vector3[] destination)
    {
        int offsetA = frameA * mesh.SourceVertexCount;
        int offsetB = frameB * mesh.SourceVertexCount;
        for (int i = 0; i < destination.Length; ++i)
            destination[i] = SampleVertex(mesh.FrameVertices, mesh.VertexIndices[i], offsetA, offsetB, alpha);
    }

    private static Vector3 SampleVertex(Mv3Vert[] frames, int sourceIndex, int offsetA, int offsetB, float alpha)
    {
        return Vector3.Lerp(ToUnityPosition(frames[offsetA + sourceIndex]), ToUnityPosition(frames[offsetB + sourceIndex]), alpha);
    }

    private static Vector3 ToUnityPosition(Mv3Vert vertex)
    {
        const float Scale = UnityPrimitivesConvertor.GameBoxMv3UnitToUnityUnit;
        // Match the CPU renderer's coordinate conversion and interpolation order.
        return new Vector3(-(float)vertex.X / Scale, (float)vertex.Y / Scale, (float)vertex.Z / Scale);
    }

    private Bounds GetMv3LocalBounds()
    {
        // Gameplay queries need the exact pose. The scene proxy uses a broader
        // clip bound for culling, and a pose is evaluated on the CPU only on demand.
        var (frameA, frameB, alpha) = _mv3Pose;
        int offsetA = frameA * _mv3Mesh.SourceVertexCount;
        int offsetB = frameB * _mv3Mesh.SourceVertexCount;
        int[] indices = _mv3Mesh.UsedSourceIndices;
        Vector3 min = SampleVertex(_mv3Mesh.FrameVertices, indices[0], offsetA, offsetB, alpha);
        Vector3 max = min;
        for (int i = 1; i < indices.Length; ++i)
        {
            Vector3 p = SampleVertex(_mv3Mesh.FrameVertices, indices[i], offsetA, offsetB, alpha);
            min = new Vector3(MathF.Min(min.x, p.x), MathF.Min(min.y, p.y), MathF.Min(min.z, p.z));
            max = new Vector3(MathF.Max(max.x, p.x), MathF.Max(max.y, p.y), MathF.Max(max.z, p.z));
        }
        return new Bounds((min + max) * 0.5f, max - min) { min = min, max = max };
    }

    private Bounds GetMv3WorldBounds()
    {
        Bounds local = GetMeshBounds();
        _mv3Component!.TransformPoseBounds(UnityUeConvert.ToUePosition(local.min), UnityUeConvert.ToUePosition(local.max),
            out var origin, out var extent);
        return new Bounds(UnityUeConvert.ToUnityPosition(origin), UnityUeConvert.ToUnityPosition(extent) * 2f);
    }

    private string FingerprintMv3Pose()
    {
        if (!_mv3Component.IsValid()) return string.Empty;
        long hash = _mv3Component!.FingerprintRenderedPose(out int vertexCount);
        return vertexCount == 0 ? string.Empty : $"{vertexCount}:{hash:x8}";
    }
}
