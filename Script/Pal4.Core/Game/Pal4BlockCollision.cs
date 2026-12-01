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

        /// <summary>
        /// Looks for a low wall directly ahead that can be jumped and a floor
        /// beyond it. PAL4's tree-trunk obstacles are low collision walls whose
        /// top is above the 30-unit step-up but below jump height.
        /// </summary>
        public bool TryFindJumpSpot(Vector3 from, Vector2 forward, float maxDistance,
            out Vector3 landing, out float obstacleTop)
        {
            landing = default;
            obstacleTop = from.Y;
            float length = forward.Length();
            if (length < 1e-4f || maxDistance <= 0) return false;
            forward /= length;
            var direction = new Vector3(forward.X, 0, forward.Y);

            const float probeDistance = 90f;
            const float bodyHeight = 20f;
            var eye = from + Vector3.UnitY * bodyHeight;
            float nearest = float.PositiveInfinity;
            foreach (Triangle triangle in _walls)
            {
                if (!triangle.TryHit(eye, direction * probeDistance, out float t)) continue;
                float distance = t * probeDistance;
                if (distance >= nearest) continue;
                nearest = distance;
                obstacleTop = MathF.Max(triangle.A.Y, MathF.Max(triangle.B.Y, triangle.C.Y));
            }

            if (float.IsPositiveInfinity(nearest)) return false;
            float height = obstacleTop - from.Y;
            if (height <= 30f || height > 260f) return false;

            // The obstacle must be close; then find a floor patch behind it.
            if (nearest > probeDistance) return false;
            float max = Math.Clamp(maxDistance, probeDistance, 420f);
            for (float distance = nearest + 25f; distance <= max; distance += 15f)
            {
                Vector3 probe = from + direction * distance;
                if (!TrySampleFloor(probe, 300f, out float floorY)) continue;
                if (MathF.Abs(floorY - from.Y) > 180f) continue;
                landing = new Vector3(probe.X, floorY, probe.Z);
                return true;
            }

            return false;
        }

        private bool TrySampleFloor(Vector3 position, float maxDrop, out float floorY)
        {
            floorY = 0;
            var start = position + Vector3.UnitY * maxDrop;
            var ray = -Vector3.UnitY * (2f * maxDrop);
            float nearest = float.PositiveInfinity;
            foreach (Triangle triangle in _floor)
            {
                if (triangle.TryHit(start, ray, out float t) && t < nearest) nearest = t;
            }

            if (float.IsPositiveInfinity(nearest)) return false;
            floorY = start.Y + ray.Y * nearest;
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

            void Test(EvfEvent ev, int a, int b, int c)
            {
                var face = new Triangle(ToVector(ev.Vertices[a].Center),
                    ToVector(ev.Vertices[b].Center), ToVector(ev.Vertices[c].Center));
                if (face.TryHit(from, to - from, out float t) && t < nearest)
                {
                    nearest = t;
                    first = ev;
                }
            }

            foreach (EvfEvent ev in events)
            {
                // EVF files also carry non-trigger helpers (walls, leaping
                // areas) with no script function and arbitrary vertex soup.
                // They must not shadow a real trigger that is farther away.
                if (string.IsNullOrEmpty(ev.Function.Function)) continue;

                // EVF volumes are prisms: the first half of the vertices is the
                // bottom ring, the second half the top ring. 4/8 corners are the
                // common quad/box cases, but the game also ships triangular (6)
                // and pentagonal (10) prisms — e.g. the Taiping village exit
                // (ev_Q02_Q02_14, 6 corners) that loads M03/1. The old fixed
                // 4/8 tables silently made those triggers unreachable.
                int count = ev.Vertices.Count;
                if (count < 4 || (count & 1) != 0) continue;
                int half = count / 2;

                if (half >= 3)
                {
                    for (int i = 1; i < half - 1; i++)
                    {
                        Test(ev, 0, i, i + 1);
                        Test(ev, half, half + i, half + i + 1);
                    }
                }

                for (int i = 0; i < half; i++)
                {
                    int next = (i + 1) % half;
                    Test(ev, i, next, half + i);
                    Test(ev, next, half + next, half + i);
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
