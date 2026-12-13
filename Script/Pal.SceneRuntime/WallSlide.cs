namespace Pal.SceneRuntime;

using System.Numerics;

public sealed partial class TriangleMesh
{
    /// <summary>
    /// Sweep an upright body horizontally against steep faces. The caller
    /// supplies the vertical interval in world coordinates and resolves ground.
    /// </summary>
    public Vector2 Slide(Vector2 from, Vector2 delta, float radius, float bottom, float top,
        Predicate<uint> blocks)
    {
        if (!(radius > 0) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        if (!(bottom < top)) throw new ArgumentOutOfRangeException(nameof(top));
        const float gap = 0.01f;
        var position = from;
        for (int pass = 0; pass < 3 && delta.LengthSquared() > 1e-8f; ++pass)
        {
            var end = position + delta;
            var query = new Bounds3(
                new(Math.Min(position.X, end.X) - radius, bottom, Math.Min(position.Y, end.Y) - radius),
                new(Math.Max(position.X, end.X) + radius, top, Math.Max(position.Y, end.Y) + radius));
            float best = 1f;
            Vector2 normal = default;
            foreach (int index in _tree.Query(query))
            {
                ref readonly var face = ref _faces[index];
                if (!blocks(face.Surface) || !face.Bounds.Overlaps(query)) continue;
                var n = Vector3.Cross(face.B - face.A, face.C - face.A);
                // Walkable slopes, undersides and degenerate triangles do not form walls.
                if (n.Y * n.Y >= 0.5f * n.LengthSquared()) continue;
                SweepFace(face, position, delta, radius, bottom, top, ref best, ref normal);
            }

            if (best >= 1f) return end;
            position += delta * Math.Max(0, best - gap / delta.Length());
            delta *= 1f - best;
            delta -= normal * Vector2.Dot(delta, normal);
        }
        return position;
    }

    private static void SweepFace(in Triangle3 face, Vector2 from, Vector2 delta, float radius,
        float bottom, float top, ref float best, ref Vector2 normal)
    {
        // Clip before projecting: a high lintel or low step must not block
        // the whole footprint of a slanted wall. Two cuts produce <= 5 points.
        Span<Vector3> polygon = stackalloc Vector3[5] { face.A, face.B, face.C, default, default };
        Span<Vector3> temp = stackalloc Vector3[4];
        int count = ClipHeight(polygon[..3], temp, bottom, true);
        if (count == 0) return;
        count = ClipHeight(temp[..count], polygon, top, false);
        if (count == 0) return;

        var a = new Vector2(polygon[count - 1].X, polygon[count - 1].Z);
        for (int i = 0; i < count; ++i)
        {
            var b = new Vector2(polygon[i].X, polygon[i].Z);
            var edge = b - a;
            float length = edge.Length();
            if (length > 1e-5f)
            {
                var tangent = edge / length;
                var outward = new Vector2(-tangent.Y, tangent.X);
                float distance = Vector2.Dot(from - a, outward);
                if (distance < 0) outward = -outward;
                float approach = -Vector2.Dot(delta, outward);
                if (approach > 1e-5f)
                {
                    // For an overlapping spawn only reject deeper penetration.
                    float t = Math.Max(0, Math.Abs(distance) - radius) / approach;
                    if (t < best)
                    {
                        float along = Vector2.Dot(from + delta * t - a, tangent);
                        if (along >= 0 && along <= length)
                        {
                            best = t;
                            normal = outward;
                        }
                    }
                }
            }

            // Rounded ends prevent tunnelling past short edges or sharp corners.
            var offset = from - b;
            float dot = Vector2.Dot(offset, delta);
            if (dot < 0)
            {
                float c = offset.LengthSquared() - radius * radius;
                float disc = dot * dot - delta.LengthSquared() * c;
                if (disc > 0)
                {
                    float t = Math.Max(0, c) / (MathF.Sqrt(disc) - dot);
                    if (t < best)
                    {
                        var contact = offset + t * delta;
                        if (contact.LengthSquared() > 1e-8f)
                        {
                            best = t;
                            normal = Vector2.Normalize(contact);
                        }
                    }
                }
            }
            a = b;
        }
    }

    private static int ClipHeight(ReadOnlySpan<Vector3> input, Span<Vector3> output, float y, bool above)
    {
        int count = 0;
        Vector3 a = input[^1];
        foreach (var b in input)
        {
            bool insideA = above ? a.Y >= y : a.Y <= y;
            bool insideB = above ? b.Y >= y : b.Y <= y;
            if (insideA != insideB)
                output[count++] = Vector3.Lerp(a, b, (y - a.Y) / (b.Y - a.Y));
            if (insideB) output[count++] = b;
            a = b;
        }
        return count;
    }
}
