namespace Pal5.Core.Game
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Formats;

    /// <summary>Loaded PAL5 map: terrain heightfield, placed objects and atmosphere.</summary>
    public sealed class Pal5Scene
    {
        internal Pal5IndoorFloor? IndoorFloor { get; private init; }
        public int MapId { get; init; }
        public string Name { get; init; } = string.Empty;
        public List<Pal5MapBlock> Blocks { get; init; } = new();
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

        public bool TryHeightAt(float x, float z, out float y)
        {
            if (IndoorFloor?.Sample(x, z) is float surface)
            {
                y = surface;
                return true;
            }
            foreach (Pal5MapBlock block in Blocks)
            {
                foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
                {
                    if (x >= patch.MinX && x <= patch.MinX + Pal5TerrainFile.PatchWorldSize &&
                        z >= patch.MinZ && z <= patch.MinZ + Pal5TerrainFile.PatchWorldSize)
                    {
                        y = patch.HeightAt(x, z);
                        return true;
                    }
                }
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
