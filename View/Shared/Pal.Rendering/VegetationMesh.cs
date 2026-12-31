using System.Numerics;

namespace Pal.Rendering;

/// <summary>Two-sided vegetation geometry. A tuft uses ordinary textured
/// quads. Camera-facing cards also carry corner, wind and crown offsets.</summary>
public readonly record struct VegetationVertex(Vector3 Position, Vector2 Uv, Vector4 Color,
    Vector2 Corner, Vector4 Wind);

/// <summary>Store one record per quad until upload. The three backends use
/// the same index order for their two-sided passes.</summary>
public sealed class VegetationMesh
{
    private readonly record struct Quad(Vector3 Origin, Vector3 Right, Vector3 Up,
        Vector4 Rect, Vector4 Bottom, Vector4 Top, Vector4 Wind, float Half);
    private readonly List<Quad> _quads = new();
    private static readonly int[] CardTriangles = [0,1,4, 1,3,4, 3,2,4, 0,4,2];
    private static readonly int[] BladeTriangles = [0,2,1, 1,2,3];
    public bool Billboard { get; }
    public int Count => _quads.Count;
    private int Stride => Billboard ? 5 : 4;
    public int VertexCount => Count * Stride;

    public VegetationMesh(bool billboard) => Billboard = billboard;

    public void AddCard(Vector3 center, Vector3 right, Vector3 up, float half, Vector4 uv, Vector4 tint, Vector4 wind)
    {
        if (!Billboard) throw new InvalidOperationException("Expected a billboard batch");
        _quads.Add(new Quad(center, right, up, uv, tint, tint, wind, half));
    }

    public void AddBlade(Vector3 left, Vector3 right, float bottom, float top, Vector4 uv,
        float bottomWind, float topWind)
    {
        if (Billboard) throw new InvalidOperationException("Expected a blade batch");
        _quads.Add(new Quad(left, right, new Vector3(bottom, top, 0), uv,
            new Vector4(bottomWind, 0, 0, 1), new Vector4(topWind, 0, 0, 1), default, 0));
    }

    public VegetationVertex Vertex(int index)
    {
        int stride = Stride;
        var q = _quads[index / stride];
        int i = index % stride;
        Vector4 uv = q.Rect;
        if (Billboard)
        {
            if (i == 4)
                return new(q.Origin, new Vector2((uv.X + uv.Z) * .5f, (uv.Y + uv.W) * .5f), q.Top, default, q.Wind);
            var corner = new Vector2(i < 2 ? -q.Half : q.Half, i % 2 == 0 ? q.Half : -q.Half);
            var point = q.Origin + corner.X * q.Right + corner.Y * q.Up;
            return new(point, new Vector2(i < 2 ? uv.X : uv.Z, i % 2 == 0 ? uv.Y : uv.W), q.Top, corner, q.Wind);
        }
        var position = i % 2 == 0 ? q.Origin : q.Right;
        position.Y += i < 2 ? q.Up.X : q.Up.Y;
        return new(position, new Vector2(i % 2 == 0 ? uv.X : uv.Z, i < 2 ? uv.W : uv.Y),
            i < 2 ? q.Bottom : q.Top, default, default);
    }

    public int[] CopyIndices()
    {
        int[] template = Billboard ? CardTriangles : BladeTriangles;
        int[] result = new int[template.Length * Count];
        int cursor = 0;
        for (int q = 0; q < Count; ++q)
            foreach (int vertex in template) result[cursor++] = q * Stride + vertex;
        return result;
    }
}
