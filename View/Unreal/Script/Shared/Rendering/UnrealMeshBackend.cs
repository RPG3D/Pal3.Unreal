using System.Numerics;
using Pal.Rendering;
using UnrealSharp.CoreUObject;
using UnrealSharp.Engine;

namespace ManagedPalUnreal.Rendering;

/// <summary>Borrow a stream for one upload. MeshBatch owns slot aggregation
/// and the native static mesh library owns GPU creation.</summary>
public sealed class UnrealMeshBackend
{
    public List<FVector> Positions { get; }
    public List<FVector> Normals { get; }
    public List<FVector2D> Uv { get; }
    public List<FVector2D> Secondary { get; }
    public FLinearColor[] Colors { get; }
    public Vector3 Center { get; private set; }

    private UnrealMeshBackend(int count, bool colors)
    {
        Positions = new(count);
        Normals = new(count);
        Uv = new(count);
        Secondary = new(count);
        Colors = colors ? new FLinearColor[count] : [];
    }

    public static UnrealMeshBackend Prepare<T>(T source, Vector2 inset = default,
        Func<Vector3, FVector2D>? secondaryFromNormal = null) where T : struct, IMeshSource
    {
        var buffers = new UnrealMeshBackend(source.VertexCount, source.HasColors);
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < source.VertexCount; i++)
        {
            var v = source.Vertex(i, inset, flipV: false);
            min = Vector3.Min(min, v.Position);
            max = Vector3.Max(max, v.Position);
            buffers.Positions.Add(new FVector(v.Position.Z, -v.Position.X, v.Position.Y));
            buffers.Normals.Add(new FVector(v.Normal.Z, -v.Normal.X, v.Normal.Y));
            buffers.Uv.Add(new FVector2D(v.Uv.X, v.Uv.Y));
            if (source.HasSecondaryUv)
                buffers.Secondary.Add(new FVector2D(v.LightmapUv.X, v.LightmapUv.Y));
            else if (secondaryFromNormal != null)
                buffers.Secondary.Add(secondaryFromNormal(v.Normal));
            if (source.HasColors)
            {
                var c = source.Color(i);
                buffers.Colors[i] = new FLinearColor(c.X, c.Y, c.Z, c.W);
            }
        }
        buffers.Center = (min + max) * .5f;
        return buffers;
    }

    public static MeshBatch Vegetation(VegetationMesh source, UMaterialInterface material,
        UMaterialInterface? edge = null)
    {
        int count = source.VertexCount;
        var vertices = new FVector[count];
        var uv = new FVector2D[count];
        var colors = new FLinearColor[count];
        var corners = source.Billboard ? new FVector2D[count] : null;
        var wind = source.Billboard ? new FVector2D[count] : null;
        var offsets = source.Billboard ? new FVector2D[count] : null;
        for (int i = 0; i < count; ++i)
        {
            var v = source.Vertex(i);
            vertices[i] = new FVector(v.Position.Z, -v.Position.X, v.Position.Y);
            uv[i] = new FVector2D(v.Uv.X, v.Uv.Y);
            colors[i] = new FLinearColor(v.Color.X, v.Color.Y, v.Color.Z, v.Color.W);
            if (corners == null) continue;
            corners[i] = new FVector2D(v.Corner.X, v.Corner.Y);
            wind![i] = new FVector2D(v.Wind.X, v.Wind.Y);
            offsets![i] = new FVector2D(v.Wind.Z, v.Wind.W);
        }
        var batch = new MeshBatch();
        int[] indices = source.CopyIndices();
        void Add(UMaterialInterface mat) =>
            batch.Add(mat, vertices, indices, uv, uv1: corners, uv2: wind, uv3: offsets, colors: colors);
        Add(material);
        if (edge != null) Add(edge);
        return batch;
    }
}
