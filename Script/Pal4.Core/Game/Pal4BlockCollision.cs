namespace Pal4.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;
    using Pal4.Core.Formats;

    /// <summary>Diagnostic values from one jump-spot probe (CLI/RE use).</summary>
    public sealed class Pal4JumpProbe
    {
        public float NearestWallDistance { get; set; } = float.PositiveInfinity;
        public float ObstacleTop { get; set; }
        public float ObstacleHeight { get; set; }
        public float WallNormalY { get; set; }
        public bool Wide { get; set; }
        public bool HasLanding { get; set; }
        public float LandingDistance { get; set; }
        public float LandingFloorY { get; set; }

        public override string ToString() =>
            $"wall={NearestWallDistance:0.#} top={ObstacleTop:0.#} h={ObstacleHeight:0.#} nY={WallNormalY:0.##} wide={Wide} " +
            $"landing={(HasLanding ? $"{LandingDistance:0.#}@y{LandingFloorY:0.#}" : "none")}";
    }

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
            out Vector3 landing, out float obstacleTop) =>
            TryFindJumpSpot(from, forward, maxDistance, out landing, out obstacleTop, out _);

        public bool TryFindJumpSpot(Vector3 from, Vector2 forward, float maxDistance,
            out Vector3 landing, out float obstacleTop, out Pal4JumpProbe probe)
        {
            landing = default;
            obstacleTop = from.Y;
            probe = new Pal4JumpProbe();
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
                Vector3 normal = Vector3.Normalize(Vector3.Cross(triangle.B - triangle.A, triangle.C - triangle.A));
                probe.WallNormalY = MathF.Abs(normal.Y);
            }

            probe.NearestWallDistance = nearest;
            probe.ObstacleTop = obstacleTop;
            probe.ObstacleHeight = obstacleTop - from.Y;
            if (float.IsPositiveInfinity(nearest)) return false;
            float height = obstacleTop - from.Y;
            if (height <= 30f || height > 260f) return false;

            // Narrow obstacles (石沉溪洞's ice spikes) must not qualify.
            // A jumpable fallen trunk spans the path: rays offset to both
            // sides hit a wall at the same depth. A cone/spike leaves at
            // least one side clear.
            var side = new Vector3(direction.Z, 0, -direction.X);
            bool leftHit = false, rightHit = false;
            foreach (Triangle triangle in _walls)
            {
                if (!leftHit &&
                    triangle.TryHit(eye + side * 16f, direction * probeDistance, out float tl) &&
                    MathF.Abs(tl * probeDistance - nearest) <= 35f)
                {
                    leftHit = true;
                }

                if (!rightHit &&
                    triangle.TryHit(eye - side * 16f, direction * probeDistance, out float tr) &&
                    MathF.Abs(tr * probeDistance - nearest) <= 35f)
                {
                    rightHit = true;
                }

                if (leftHit && rightHit) break;
            }

            probe.Wide = leftHit && rightHit;
            if (!leftHit || !rightHit) return false;

            // The obstacle must be close; then find a floor patch behind it.
            if (nearest > probeDistance) return false;
            float max = Math.Clamp(maxDistance, probeDistance, 420f);
            for (float distance = nearest + 25f; distance <= max; distance += 15f)
            {
                Vector3 sample = from + direction * distance;
                if (!TrySampleFloor(sample, 300f, out float floorY)) continue;
                if (MathF.Abs(floorY - from.Y) > 180f) continue;
                landing = new Vector3(sample.X, floorY, sample.Z);
                probe.HasLanding = true;
                probe.LandingDistance = distance;
                probe.LandingFloorY = floorY;
                return true;
            }

            return false;
        }

        /// <summary>
        /// True when the point lies inside a designer jump marker. PAL4 marks
        /// jump spots with EVF volumes that carry no script function: M03
        /// uses flat <c>leaping_area*</c> polygons and M05/M10 use <c>wall*</c>
        /// prisms around fence segments. These volumes are the only authored
        /// marker; the original does not derive jumping from obstacle height.
        /// </summary>
        public static bool IsInsideJumpZone(EvfEvent ev, Vector3 position) =>
            IsInsideVolume(ev, position);

        /// <summary>Tolerant XZ proximity to a jump marker's polygon. Landing
        /// on the far bank can put the player just outside a flat
        /// leaping_area; the original still shows the return prompt there.</summary>
        public static bool IsNearJumpZone(EvfEvent ev, Vector3 position, float maxDistance)
        {
            int count = ev.Vertices.Count;
            if (count < 3) return false;
            int half = (count & 1) == 0 ? count / 2 : count;
            bool prism = false;
            if (half >= 3 && half * 2 == count)
            {
                prism = true;
                for (int i = 0; i < half; i++)
                {
                    Vec3f bottom = ev.Vertices[i].Center;
                    Vec3f top = ev.Vertices[i + half].Center;
                    if (MathF.Abs(bottom.X - top.X) > 1f ||
                        MathF.Abs(bottom.Z - top.Z) > 1f)
                    {
                        prism = false;
                        break;
                    }
                }
            }
            int ringCount = prism ? half : count;
            if (MathF.Abs(position.Y - ev.Vertices[0].Center.Y) > 220f) return false;
            float maxSq = maxDistance * maxDistance;
            for (int i = 0, j = ringCount - 1; i < ringCount; j = i++)
            {
                Vec3f a = ev.Vertices[i].Center;
                Vec3f b = ev.Vertices[j].Center;
                float abx = b.X - a.X, abz = b.Z - a.Z;
                float apx = position.X - a.X, apz = position.Z - a.Z;
                float denom = abx * abx + abz * abz;
                float t = denom > 1e-6f
                    ? Math.Clamp((apx * abx + apz * abz) / denom, 0f, 1f) : 0f;
                float dx = apx - abx * t, dz = apz - abz * t;
                if (dx * dx + dz * dz <= maxSq) return true;
            }
            return false;
        }

        /// <summary>
        /// Point-in-volume test for EVF prisms and flat polygons. Script
        /// trigger volumes use the same bottom/top ring layout as jump markers.
        /// </summary>
        public static bool IsInsideVolume(EvfEvent ev, Vector3 position)
        {
            int count = ev.Vertices.Count;
            if (count < 3) return false;

            // Prisms store the bottom ring first and the top ring second.
            // Flat leaping areas repeat the same ring twice at one height, so
            // a vertical offset is what distinguishes the two layouts.
            int half = (count & 1) == 0 ? count / 2 : count;
            bool prism = false;
            if (half >= 3 && half * 2 == count)
            {
                // Prisms repeat the same ring at two heights, so their XZ
                // corners match between halves. A flat leaping_area polygon
                // has 6 different corners and a sloped terrain height; the
                // old average-Y test misread it as a prism and only tested
                // the first triangle, which made jump prompts one-sided.
                prism = true;
                for (int i = 0; i < half; i++)
                {
                    Vec3f bottom = ev.Vertices[i].Center;
                    Vec3f top = ev.Vertices[i + half].Center;
                    if (MathF.Abs(bottom.X - top.X) > 1f ||
                        MathF.Abs(bottom.Z - top.Z) > 1f)
                    {
                        prism = false;
                        break;
                    }
                }
            }

            int ringCount = prism ? half : count;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                float y = ev.Vertices[i].Center.Y;
                minY = MathF.Min(minY, y);
                maxY = MathF.Max(maxY, y);
            }

            // The capsule stands on the authored ground; keep a tolerant
            // vertical window so a few units of floor offset still count.
            if (position.Y < minY - 80f || position.Y > maxY + 80f) return false;

            bool inside = false;
            for (int i = 0, j = ringCount - 1; i < ringCount; j = i++)
            {
                Vec3f a = ev.Vertices[i].Center;
                Vec3f b = ev.Vertices[j].Center;
                if ((a.Z > position.Z) != (b.Z > position.Z) &&
                    position.X < (b.X - a.X) * (position.Z - a.Z) / (b.Z - a.Z) + a.X)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        /// <summary>
        /// Picks the landing of a charged jump inside a designer jump zone:
        /// the farthest walkable floor the charge can reach. M03's leaping
        /// area is a chasm crossed by a root — a short charge lands on the
        /// root, a full charge reaches the far bank.
        /// </summary>
        public bool TryFindLeapLanding(Vector3 from, Vector2 forward, float maxDistance,
            out Vector3 landing, out float distance)
        {
            landing = default;
            distance = 0f;
            float length = forward.Length();
            if (length < 1e-4f || maxDistance <= 0) return false;
            forward /= length;
            var direction = new Vector3(forward.X, 0, forward.Y);
            float max = Math.Clamp(maxDistance, 60f, 420f);
            Vector3 last = default;
            float lastDistance = 0f;
            for (float d = 45f; d <= max; d += 15f)
            {
                Vector3 sample = from + direction * d;
                if (!TrySampleFloor(sample, 300f, out float floorY) ||
                    MathF.Abs(floorY - from.Y) > 180f)
                {
                    continue;
                }

                last = new Vector3(sample.X, floorY, sample.Z);
                lastDistance = d;
            }

            if (lastDistance <= 0f) return false;
            landing = last;
            distance = lastDistance;
            return true;
        }

        /// <summary>
        /// Finds a floor patch behind an obstacle at a given distance range.
        /// Used by the GOB-prop jump path where the obstacle itself is a
        /// placed prop (not a block-wall triangle).
        /// </summary>
        public bool TryFindLanding(Vector3 from, Vector2 forward, float startDistance, float maxDistance,
            out Vector3 landing)
        {
            landing = default;
            float length = forward.Length();
            if (length < 1e-4f) return false;
            forward /= length;
            var direction = new Vector3(forward.X, 0, forward.Y);
            float max = Math.Clamp(maxDistance, 0f, 420f);
            // Narrow maze paths can miss the straight line; try small lateral
            // offsets before giving up.
            ReadOnlySpan<float> lateral = stackalloc float[] { 0f, -30f, 30f, -60f, 60f };
            for (float distance = MathF.Max(25f, startDistance); distance <= max; distance += 15f)
            {
                Vector3 center = from + direction * distance;
                var side = new Vector3(direction.Z, 0, -direction.X);
                foreach (float offset in lateral)
                {
                    Vector3 sample = center + side * offset;
                    if (!TrySampleFloor(sample, 300f, out float floorY)) continue;
                    if (MathF.Abs(floorY - from.Y) > 180f) continue;
                    landing = new Vector3(sample.X, floorY, sample.Z);
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Coarse bounding-box test for EVF diagnostics. Four-corner events
        /// are trigger quads rather than closed prisms, so the strict
        /// point-in-volume test does not apply to them; this keeps
        /// <c>trigger-state</c> useful for both layouts.
        /// </summary>
        public static bool IsInsideTriggerBounds(EvfEvent ev, Vector3 position, float margin = 20f)
        {
            if (ev.Vertices.Count == 0) return false;
            float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
            float minZ = float.PositiveInfinity, maxZ = float.NegativeInfinity;
            foreach (EvfTriggerVertex vertex in ev.Vertices)
            {
                Vec3f p = vertex.Center;
                minX = MathF.Min(minX, p.X); maxX = MathF.Max(maxX, p.X);
                minY = MathF.Min(minY, p.Y); maxY = MathF.Max(maxY, p.Y);
                minZ = MathF.Min(minZ, p.Z); maxZ = MathF.Max(maxZ, p.Z);
            }

            return position.X >= minX - margin && position.X <= maxX + margin &&
                   position.Y >= minY - margin && position.Y <= maxY + margin &&
                   position.Z >= minZ - margin && position.Z <= maxZ + margin;
        }

        /// <summary>CLI diagnostic wrapper around the floor ray.</summary>
        public bool DebugSampleFloor(Vector3 position, out float floorY) =>
            TrySampleFloor(position, 300f, out floorY);

        /// <summary>CLI diagnostic floor ray with a custom drop distance.</summary>
        public bool DebugSampleFloor(Vector3 position, float maxDrop, out float floorY) =>
            TrySampleFloor(position, maxDrop, out floorY);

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
                // Conservative segment-AABB rejection: camera probes test many
                // wall triangles, and most are nowhere near the boom.
                Vector3 triangleMin = Vector3.Min(A, Vector3.Min(B, C));
                Vector3 triangleMax = Vector3.Max(A, Vector3.Max(B, C));
                Vector3 end = origin + displacement;
                Vector3 segmentMin = Vector3.Min(origin, end);
                Vector3 segmentMax = Vector3.Max(origin, end);
                if (triangleMax.X < segmentMin.X || triangleMin.X > segmentMax.X ||
                    triangleMax.Y < segmentMin.Y || triangleMin.Y > segmentMax.Y ||
                    triangleMax.Z < segmentMin.Z || triangleMin.Z > segmentMax.Z)
                {
                    return false;
                }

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
