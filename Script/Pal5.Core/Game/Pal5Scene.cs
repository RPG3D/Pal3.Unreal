namespace Pal5.Core.Game
{
    using System.Collections.Generic;
    using System.IO;
    using Pal5.Core.Formats;

    /// <summary>Loaded PAL5 map: terrain heightfield, placed objects and atmosphere.</summary>
    public sealed class Pal5Scene
    {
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

            return new Pal5Scene
            {
                MapId = mapId,
                Name = name,
                Blocks = data.LoadMapBlocks(name),
                Nod = data.LoadNod(name),
                Env = data.LoadEnv(name),
                Paths = paths,
                Info = data.Maps.Find(mapId),
            };
        }

        public float HeightAt(float x, float z)
        {
            foreach (Pal5MapBlock block in Blocks)
            {
                foreach (Pal5TerrainPatch patch in block.Terrain.Patches)
                {
                    if (x >= patch.MinX && x <= patch.MinX + Pal5TerrainFile.PatchWorldSize &&
                        z >= patch.MinZ && z <= patch.MinZ + Pal5TerrainFile.PatchWorldSize)
                    {
                        return patch.HeightAt(x, z);
                    }
                }
            }

            return 0f;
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
