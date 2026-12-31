using System.Numerics;

namespace Pal.Rendering;

public readonly record struct RenderVertex(Vector3 Position, Vector3 Normal, Vector2 Uv, Vector2 LightmapUv)
{
    public RenderVertex Sanitize()
    {
        var p = Position;
        if (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z))
            throw new InvalidDataException("Non-finite mesh position");
        float length = Normal.LengthSquared();
        var n = !float.IsFinite(length) || length < 1e-8f ? Vector3.UnitY : Vector3.Normalize(Normal);
        return new(p, n, Finite(Uv), Finite(LightmapUv));
    }

    private static Vector2 Finite(Vector2 value) =>
        new(float.IsFinite(value.X) ? value.X : 0, float.IsFinite(value.Y) ? value.Y : 0);

    // Lightmap edges depend on the actual uploaded texture size, not the archive.
    public RenderVertex ForUpload(Vector2 inset, bool flipV = false)
    {
        var lm = Vector2.Clamp(LightmapUv, inset, Vector2.One - inset);
        var uv = Uv;
        if (flipV) { uv.Y = 1 - uv.Y; lm.Y = 1 - lm.Y; }
        return new(Position, Normal, uv, lm);
    }
}

/// <summary>Borrowed Y-up triangle stream. An adapter may write directly
/// into native arrays. CopyIndices(false) returns canonical winding.</summary>
public interface IMeshSource
{
    int VertexCount { get; }
    bool HasSecondaryUv { get; }
    bool HasColors { get; }
    RenderVertex Vertex(int index, Vector2 inset, bool flipV);
    Vector4 Color(int index);
    int[] CopyIndices(bool reverse);
}

/// <summary>Canonical scene-space geometry. Owns the supplied buffers after construction.
/// An adapter may read them through the end of the upload call.</summary>
public sealed class RenderMesh
{
    private readonly RenderVertex[] _vertices;
    private readonly int[] _indices;
    public ReadOnlySpan<RenderVertex> Vertices => _vertices;
    public ReadOnlySpan<int> Indices => _indices;
    public Vector3 Min { get; }
    public Vector3 Max { get; }

    public bool HasSecondaryUv { get; }
    public ReadOnlySpan<Vector4> Colors => _colors;
    private readonly Vector4[]? _colors;
    private readonly Vector4[]? _custom;
    public ReadOnlySpan<Vector4> Custom0 => _custom;

    public static RenderMesh Capture(VegetationMesh source)
    {
        var vertices = new RenderVertex[source.VertexCount];
        var colors = new Vector4[vertices.Length];
        var extra = source.Billboard ? new Vector4[vertices.Length] : null;
        for (int i = 0; i < vertices.Length; ++i)
        {
            var v = source.Vertex(i);
            vertices[i] = new RenderVertex(v.Position, Vector3.UnitY, v.Uv, v.Corner);
            colors[i] = v.Color;
            if (extra != null) extra[i] = v.Wind;
        }
        return new RenderMesh(vertices, source.CopyIndices(), source.Billboard, colors, extra);
    }

    // A recording or deferred backend must take a snapshot before returning.
    public static RenderMesh Capture<T>(T source) where T : struct, IMeshSource
    {
        var vertices = new RenderVertex[source.VertexCount];
        Vector4[]? colors = source.HasColors ? new Vector4[source.VertexCount] : null;
        for (int i = 0; i < vertices.Length; ++i)
        {
            vertices[i] = source.Vertex(i, default, false);
            if (colors != null) colors[i] = source.Color(i);
        }
        return new RenderMesh(vertices, source.CopyIndices(false), source.HasSecondaryUv, colors);
    }

    public RenderMesh(RenderVertex[] vertices, int[] indices, bool hasSecondaryUv = true, Vector4[]? colors = null,
        Vector4[]? custom0 = null)
    {
        if (vertices.Length == 0 || indices.Length == 0 || indices.Length % 3 != 0)
            throw new InvalidDataException("Expected indexed triangles");
        foreach (int i in indices)
            if ((uint)i >= (uint)vertices.Length) throw new InvalidDataException($"Invalid mesh index {i}");

        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = vertices[i].Sanitize();
            min = Vector3.Min(min, vertices[i].Position);
            max = Vector3.Max(max, vertices[i].Position);
        }
        if (colors != null && colors.Length != vertices.Length)
            throw new InvalidDataException("Vertex colors must span the entire mesh");
        HasSecondaryUv = hasSecondaryUv;
        if (custom0 != null && custom0.Length != vertices.Length)
            throw new InvalidDataException("Custom vertex attributes must span the entire mesh");
        _custom = custom0;
        _colors = colors;
        _vertices = vertices;
        _indices = indices;
        IndexList = Array.AsReadOnly(indices);
        Min = min;
        Max = max;
    }

    // Some native bridges consume IList<int> directly, others require an array.
    public IList<int> IndexList { get; }

    public static void ReverseWinding(Span<int> indices)
    {
        if (indices.Length % 3 != 0) throw new InvalidDataException("Expected triangle indices");
        for (int i = 0; i < indices.Length; i += 3)
            (indices[i+1],indices[i+2]) = (indices[i+2],indices[i+1]);
    }

    public int[] CopyIndices(bool reverse)
    {
        var indices = (int[])_indices.Clone();
        if (reverse) ReverseWinding(indices);
        return indices;
    }
}
