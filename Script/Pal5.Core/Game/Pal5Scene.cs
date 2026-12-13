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
        public Pal5PathFile? Paths { get; init; }
        public Pal5MapInfo? Info { get; init; }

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
            if (CollisionMesh.Count == 0)
                return TryHeightAt(point.X, point.Y, out height) && Math.Abs(height - feet) <= 3f * distance;
            var start = new Vector3(point.X, feet + stepHeight, point.Y);
            var end = new Vector3(point.X, feet - 1.5f * stepHeight, point.Y);
            bool support = CollisionMesh.Trace(start, end, out var hit, Walkable);
            var patch = _terrain?.Find(point.X, point.Y);
            float terrain = patch?.HeightAt(point.X, point.Y) ?? float.NegativeInfinity;
            if (support && (terrain < hit.Position.Y || terrain > start.Y))
            {
                height = hit.Position.Y;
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
