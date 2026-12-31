namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Numerics;
    using Pal.SceneRuntime;
    using Pal5.Core.Formats;

    /// <summary>Loaded PAL5 map: terrain heightfield, placed objects and atmosphere.</summary>
    public sealed class Pal5Scene
    {
        internal Pal5IndoorFloor? IndoorFloor { get; private init; }
        internal Dictionary<int, (Pal5NpcState Actor, Pal5IndoorFloor Hull)> Platforms { get; private set; } = new();

        // A legacy save probe shares immutable terrain, not live NPCs.
        internal Pal5Scene ForMapProbe()
        {
            var copy = (Pal5Scene)MemberwiseClone();
            copy.Platforms = new();
            return copy;
        }

        private float PlatformHeight(float x, float z, float below, float ceiling, Pal5NpcState? ignore = null)
        {
            foreach (var (actor, hull) in Platforms.Values)
            {
                var scale = actor.Scale;
                if (actor == ignore || !actor.Visible || scale.X == 0 || scale.Z == 0 || scale.Y <= 0) continue;
                var forward = actor.Facing;
                float dx = x - actor.Position.X, dz = z - actor.Position.Z;
                float localX = (dx * forward.Y - dz * forward.X) / scale.X;
                float localZ = (dx * forward.X + dz * forward.Y) / scale.Z;
                if (hull.Sample(localX, localZ, (ceiling - actor.Position.Y) / scale.Y) is float y)
                    below = Math.Max(below, actor.Position.Y + y * scale.Y);
            }
            return below;
        }

        public int MapId { get; init; }
        public string Name { get; init; } = string.Empty;
        private readonly PatchGrid<Pal5TerrainPatch>? _terrain;
        private readonly Lazy<TriangleMesh>? _collision;
        public IReadOnlyList<Pal5MapBlock> Blocks
        {
            get;
            init
            {
                field = value;
                _terrain = new PatchGrid<Pal5TerrainPatch>(value.SelectMany(b => b.Terrain.Patches),
                    Pal5TerrainFile.PatchWorldSize, patch => new Vector2(patch.MinX, patch.MinZ));
                _collision = new Lazy<TriangleMesh>(() => new TriangleMesh(value
                    .SelectMany(b => b.Ctr?.ExplicitFaces() ?? []).Distinct()));
            }
        } = [];
        public Pal5NodFile Nod { get; init; } = new();
        public Pal5EnvFile? Env { get; init; }
        private Lazy<Pal5WalkGrid?>? _walkGrid;
        public Pal5WalkGrid? WalkGrid => _walkGrid?.Value;

        private static Pal5WalkGrid? LoadWalkGrid(Pal5GameData data, string name)
        {
            string path = $"/Map/{name}/servermap.bpd";
            try
            {
                return data.Vfs.Exists(path) ? Pal5WalkGrid.Read(data.Vfs.ReadAllBytes(path)) : null;
            }
            catch (Exception error) when (error is InvalidDataException or IOException)
            {
                Console.Error.WriteLine($"[PAL5] Ignoring {path}: {error.Message}");
                return null;
            }
        }

        public Pal5PathFile? Paths { get; init; }
        public Pal5MapInfo? Info { get; init; }

        // At full visibility the retail terrain VS scales both ENV fractions
        // by VisLenScale. Maps omitting it use 5000 (verified against c23).
        public float VisibilityDistance => Visibility(Info);
        public static float Visibility(Pal5MapInfo? info) =>
            info?.VisLenScale is > 0f and < 50000f ? info.VisLenScale.Value : 5000f;

        public (float Start, float End)? FogRange => ResolveFogRange(Env, Info);

        public static (float Start, float End)? ResolveFogRange(Pal5EnvFile? env, Pal5MapInfo? info)
        {
            if (env == null) return null;
            float visibility = Visibility(info);
            float start = env.FogParamA * visibility;
            float end = env.FogParamB * visibility;
            // Interior maps commonly use the reversed pair (1, 0).
            return start >= 0f && float.IsFinite(end) && end - start >= 1f ? (start, end) : null;
        }

        public static Pal5Scene Load(Pal5GameData data, int mapId)
        {
            string name = data.MapName(mapId) ?? throw new KeyNotFoundException($"PAL5 map id {mapId} is not in MapInfo.ini");
            Pal5PathFile? paths = null;
            string pathFile = $"/Map/{name}/PathFile.pth";
            if (data.Vfs.Exists(pathFile))
            {
                try { paths = Pal5PathFile.Read(data.Vfs.ReadAllBytes(pathFile)); }
                catch (InvalidDataException) { paths = null; }
            }

            var nod = data.LoadNod(name);
            return new Pal5Scene
            {
                MapId = mapId,
                _walkGrid = new(() => LoadWalkGrid(data, name)),
                Name = name,
                Blocks = data.LoadMapBlocks(name),
                Nod = nod,
                IndoorFloor = name.StartsWith("sn_", StringComparison.OrdinalIgnoreCase) ||
                    (data.Profile.ScriptedTitle && mapId == data.Profile.TitleMap)
                    ? Pal5IndoorFloor.Load(data, nod) : null,
                Env = data.LoadEnv(name),
                Paths = paths,
                Info = data.Maps.Find(mapId),
            };
        }

        public float HeightAt(float x, float z) => TryHeightAt(x, z, out float y) ? y : 0;

        // Script positions only carry XZ. At bridges and raised courtyards
        // the heightfield is the riverbed. Follow the walkable collision deck
        // instead, keeping explicit 3D placement and camera queries separate.
        public float ActorHeightAt(float x, float z, float? feet = null) => NpcHeightAt(null, x, z, feet);

        internal float NpcHeightAt(Pal5NpcState? npc, float x, float z, float? feet = null)
        {
            float terrain = HeightAt(x, z);
            if (IndoorFloor == null && WalkGrid is { } grid && !grid.Allows(new(x, z))) return terrain;
            // For a moving character restrict the probe to the current step
            // so crossing under a platform doesn't jump up to the floor above.
            float top = feet.HasValue ? feet.Value + 10f : MathF.Max(terrain, 0f) + 10000f;
            float support = PlatformHeight(x, z, terrain, top, npc);
            if (IndoorFloor != null) return support;
            if (top > terrain && CollisionMesh.Trace(new(x, top, z), new(x, terrain, z),
                    out var hit, Walkable))
                return Math.Max(support, hit.Position.Y);
            if (support > terrain) return support;
            // Some outdoor maps only have a CTR deck above placeholder terrain.
            // Bridge tiny gaps for scripted XZ spawns, never for a moving actor.
            if (!feet.HasValue && WalkGrid == null && CollisionMesh.Count > 0)
            {
                for (int radius = 16; radius <= 48; radius += 16)
                for (int i = 0; i < 8; ++i)
                {
                    float angle = i * MathF.PI / 4;
                    float sin = MathF.Sin(angle);
                    float cos = MathF.Cos(angle);
                    float nx = x + cos * radius, nz = z + sin * radius;
                    if (CollisionMesh.Trace(new(nx, top, nz), new(nx, terrain, nz), out var near, Walkable))
                        return near.Position.Y;
                }
            }
            return terrain;
        }

        /// <summary>Raw CTR faces, including non-blocking surfaces.</summary>
        public TriangleMesh CollisionMesh => _collision?.Value ?? EmptyMesh.Value;
        private static readonly Lazy<TriangleMesh> EmptyMesh = new(() => new TriangleMesh([]));

        // The retail [^] and [^~] helpers both include barriers. Only their
        // steep sides in the body band block a step. Keep kind 16 out of it.
        private static bool BlocksPlayer(uint surface) => (surface & 0xffff) is 2 or 4;

        private static bool Walkable(Triangle3 face)
        {
            if ((face.Surface & 0xffff) != 2) return false;
            var n = Vector3.Cross(face.B - face.A, face.C - face.A);
            return n.Y > 0 && n.Y * n.Y >= 0.5f * n.LengthSquared();
        }

        // Outdoor stairs and decks may be far above the MP terrain. Probe
        // relative to the current feet, so a roof never becomes a shortcut.
        private bool TryStepHeight(Vector2 point, float feet, float distance, float stepHeight, out float height)
        {
            if (Platforms.Count == 0 && CollisionMesh.Count == 0)
                return TryHeightAt(point.X, point.Y, out height) && Math.Abs(height - feet) <= 3f * distance;
            var start = new Vector3(point.X, feet + stepHeight, point.Y);
            var end = new Vector3(point.X, feet - 1.5f * stepHeight, point.Y);
            float floor = CollisionMesh.Trace(start, end, out var hit, Walkable) ? hit.Position.Y : float.NegativeInfinity;
            floor = PlatformHeight(point.X, point.Y, floor, start.Y);
            var patch = _terrain?.Find(point.X, point.Y);
            float terrain = patch?.HeightAt(point.X, point.Y) ?? float.NegativeInfinity;
            if (floor >= end.Y && (terrain < floor || terrain > start.Y))
            {
                height = floor;
                return true;
            }
            height = terrain;
            // Preserve the terrain slope test even for slow input and small dt.
            return terrain >= end.Y && terrain <= start.Y && Math.Abs(terrain - feet) <= 3f * distance;
        }

        public Vector3 MoveAndSlide(Vector3 from, Vector2 delta)
        {
            const float radius = 9f, stepHeight = 10f, bodyHeight = 42f;
            if (!float.IsFinite(delta.LengthSquared()) || delta == Vector2.Zero) return from;
            // Re-evaluate the vertical interval as we move along a slope.
            int steps = Math.Clamp((int)MathF.Ceiling(delta.Length() / (radius * 0.5f)), 1, 16);
            Vector2 step = delta / steps;
            for (int i = 0; i < steps; i++)
            {
                var start = new Vector2(from.X, from.Z);
                var next = CollisionMesh.Slide(start, step, radius, from.Y + stepHeight,
                    from.Y + bodyHeight, BlocksPlayer);
                // Lua positioning is unrestricted. Check only actual movement
                // after wall sliding, in substeps smaller than a grid cell.
                if (WalkGrid is { } grid && !grid.Allows(next))
                {
                    var x = new Vector2(next.X, start.Y);
                    var z = new Vector2(start.X, next.Y);
                    bool canX = x != start && grid.Allows(x);
                    bool canZ = z != start && grid.Allows(z);
                    if (!canX && !canZ) break;
                    next = canX && (!canZ || Math.Abs(step.X) >= Math.Abs(step.Y)) ? x : z;
                }
                if (next == start || !TryStepHeight(next, from.Y, Vector2.Distance(next, start), stepHeight, out float height)) break;
                from = new Vector3(next.X, height, next.Y);
            }
            return from;
        }

        public bool TryHeightAt(float x, float z, out float y)
        {
            if (IndoorFloor?.Sample(x, z) is float surface)
            {
                y = surface;
                return true;
            }
            if (_terrain?.Find(x, z) is { } patch)
            {
                y = patch.HeightAt(x, z);
                return true;
            }

            y = 0f;
            return false;
        }

        public int PatchCount
        {
            get
            {
                int count = 0;
                foreach (Pal5MapBlock block in Blocks) count += block.Terrain.Patches.Count;
                return count;
            }
        }
    }
}
