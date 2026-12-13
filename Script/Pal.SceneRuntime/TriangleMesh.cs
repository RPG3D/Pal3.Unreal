namespace Pal.SceneRuntime;

using System.Numerics;

/// <summary>Surface is opaque to the spatial index. The data adapter interprets it.</summary>
public readonly record struct Triangle3(Vector3 A, Vector3 B, Vector3 C, uint Surface = 0)
{
    public Bounds3 Bounds => Bounds3.Between(A, B).Include(C);

    // Two-sided segment intersection. Ignore contact at the starting point.
    public bool Intersect(Vector3 origin, Vector3 delta, out float fraction)
    {
        fraction = 0;
        Vector3 u = B - A, v = C - A;
        Vector3 p = Vector3.Cross(delta, v);
        float determinant = Vector3.Dot(u, p);
        if (MathF.Abs(determinant) < 1e-6f) return false;
        Vector3 offset = origin - A;
        float b = Vector3.Dot(offset, p) / determinant;
        Vector3 q = Vector3.Cross(offset, u);
        float c = Vector3.Dot(delta, q) / determinant;
        fraction = Vector3.Dot(v, q) / determinant;
        return b >= 0 && c >= 0 && b + c <= 1 && fraction > 1e-5f && fraction <= 1;
    }
}

public readonly record struct SegmentHit(float Fraction, Vector3 Position, Vector3 Normal, uint Surface);

public sealed partial class TriangleMesh
{
    private readonly Triangle3[] _faces;
    private readonly StaticBvh _tree;
    public int Count => _faces.Length;

    public TriangleMesh(IEnumerable<Triangle3> faces)
    {
        _faces = faces.ToArray();
        _tree = new StaticBvh(_faces.Select(f => f.Bounds).ToArray());
    }

    public bool Trace(Vector3 from, Vector3 to, out SegmentHit hit, Predicate<Triangle3>? accept = null)
    {
        hit = default;
        Vector3 delta = to - from;
        var box = Bounds3.Between(from, to);
        int nearest = -1;
        float best = float.PositiveInfinity;
        foreach (int i in _tree.Query(box))
        {
            ref readonly var face = ref _faces[i];
            if (!face.Bounds.Overlaps(box) || !face.Intersect(from, delta, out float t) ||
                (accept != null && !accept(face))) continue;
            // Resolve co-planar hits in source order, independent of BVH sorting.
            if (t < best || (t == best && i < nearest))
            {
                nearest = i;
                best = t;
            }
        }
        if (nearest < 0) return false;
        ref readonly var surface = ref _faces[nearest];
        var normal = Vector3.Normalize(Vector3.Cross(surface.B - surface.A, surface.C - surface.A));
        hit = new(best, from + delta * best, normal, surface.Surface);
        return true;
    }
}
