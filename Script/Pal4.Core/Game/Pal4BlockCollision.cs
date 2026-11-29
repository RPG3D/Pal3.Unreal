namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Formats;

    internal sealed class Pal4BlockCollision
    {
        private readonly List<Triangle> _floor;
        private readonly List<Triangle> _walls;

        public Pal4BlockCollision(IReadOnlyList<DffClump> floor, IReadOnlyList<DffClump> walls)
        {
            _floor = BuildTriangles(floor);
            _walls = BuildTriangles(walls);
        }

        public bool TryWalk(Vector3 from, Vector2 delta, out Vector3 to)
        {
            const float stepUp = 30f;
            const float stepDown = 45f;
            const float bodyHeight = 20f;
            to = from + new Vector3(delta.X, 0, delta.Y);
            var rayStart = to + Vector3.UnitY * stepUp;
            var ray = -Vector3.UnitY * (stepUp + stepDown);
            float floorHit = float.PositiveInfinity;
            foreach (Triangle triangle in _floor)
            {
                if (triangle.TryHit(rayStart, ray, out float t) && t < floorHit)
                {
                    floorHit = t;
                }
            }

            if (float.IsPositiveInfinity(floorHit))
            {
                return false;
            }

            to = rayStart + ray * floorHit;
            Vector3 wallStart = from + Vector3.UnitY * bodyHeight;
            foreach (Triangle triangle in _walls)
            {
                if (triangle.TryHit(wallStart, to - from, out _))
                {
                    return false;
                }
            }

            return true;
        }

        public Vector3 ConstrainCamera(Vector3 focus, Vector3 desiredEye)
        {
            Vector3 offset = desiredEye - focus;
            float hit = 1f;
            bool blocked = false;
            foreach (Triangle triangle in _walls)
            {
                if (triangle.TryHit(focus, offset, out float t) && t < hit)
                {
                    hit = t;
                    blocked = true;
                }
            }

            if (!blocked)
            {
                return desiredEye;
            }

            float margin = 12f / offset.Length();
            return focus + offset * Math.Max(0.05f, hit - margin);
        }

        public static EvfEvent? FindCrossedTrigger(IReadOnlyList<EvfEvent> events, Vector3 from, Vector3 to)
        {
            EvfEvent? first = null;
            float nearest = float.PositiveInfinity;
            foreach (EvfEvent ev in events)
            {
                ReadOnlySpan<byte> indices = ev.Vertices.Count switch
                {
                    4 => [0, 1, 2, 2, 1, 3],
                    8 => [0, 2, 1, 0, 3, 2, 0, 4, 7, 0, 7, 3, 0, 5, 4, 0, 1, 5, 6, 1, 2, 6, 5, 1,
                          6, 2, 3, 6, 3, 7, 6, 7, 4, 6, 4, 5],
                    _ => [],
                };
                for (int i = 0; i < indices.Length; i += 3)
                {
                    var face = new Triangle(ToVector(ev.Vertices[indices[i]].Center),
                        ToVector(ev.Vertices[indices[i + 1]].Center), ToVector(ev.Vertices[indices[i + 2]].Center));
                    if (face.TryHit(from, to - from, out float t) && t < nearest)
                    {
                        nearest = t;
                        first = ev;
                    }
                }
            }

            return first;
        }

        private static List<Triangle> BuildTriangles(IReadOnlyList<DffClump> clumps)
        {
            var triangles = new List<Triangle>();
            foreach (DffClump clump in clumps)
            {
                foreach (DffAtomic atomic in clump.Atomics)
                {
                    Matrix4x4 transform = DffTransforms.World(clump.Frames, atomic.Frame);
                    DffGeometry geometry = clump.Geometries[atomic.Geometry];
                    if (geometry.Vertices.Count != geometry.VertexCount)
                    {
                        throw new InvalidDataException("PAL4 collision geometry has no base positions");
                    }

                    var vertices = new Vector3[geometry.Vertices.Count];
                    for (int i = 0; i < vertices.Length; i++)
                    {
                        vertices[i] = Vector3.Transform(ToVector(geometry.Vertices[i]), transform);
                    }

                    foreach (var triangle in geometry.Triangles)
                    {
                        triangles.Add(new Triangle(vertices[triangle.A], vertices[triangle.B], vertices[triangle.C]));
                    }
                }
            }

            return triangles;
        }

        private static Vector3 ToVector(Vec3f v) => new(v.X, v.Y, v.Z);

        private readonly record struct Triangle(Vector3 A, Vector3 B, Vector3 C)
        {
            public bool TryHit(Vector3 origin, Vector3 displacement, out float t)
            {
                t = 0;
                Vector3 u = B - A;
                Vector3 v = C - A;
                Vector3 p = Vector3.Cross(displacement, v);
                float det = Vector3.Dot(u, p);
                if (MathF.Abs(det) < 1e-6f)
                {
                    return false;
                }

                Vector3 offset = origin - A;
                float b = Vector3.Dot(offset, p) / det;
                Vector3 q = Vector3.Cross(offset, u);
                float c = Vector3.Dot(displacement, q) / det;
                t = Vector3.Dot(v, q) / det;
                return b >= 0 && c >= 0 && b + c <= 1 && t > 1e-5f && t <= 1;
            }
        }
    }
}
