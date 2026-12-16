using System.Buffers.Binary;
using System.Numerics;
using Pal3.Core.DataReader.Pol;
using Pal3.Core.Primitives;
using Result = Pal3.Core.DataReader.Pol.PolLightmapAtlas.Result;

static class LightmapTest
{
    public static void Run(Action<bool, string> check)
    {
        var page = new PolLightmapAtlas();
        var image = new byte[128 + 4 * 8];
        "DDS "u8.CopyTo(image);
        image[4] = 124;
        image[12] = image[16] = 8;
        image[76] = 32;
        image[80] = 4;
        "DXT1"u8.CopyTo(image.AsSpan(84));
        for (int i = 0; i < 4; ++i) image.AsSpan(128 + 8 * i, 8).Fill((byte)(i + 1));
        check(page.Add("short", image[..^1]) == Result.Unsupported, "reject truncated BC1");
        image[87] = (byte)'3';
        check(page.Add("bc2", image) == Result.Unsupported, "separate unsupported lightmaps");
        image[87] = (byte)'1';
        check(page.Add("a", image) == Result.Added && page.Add("b", image) == Result.Added,
            "pack adjacent lightmaps");
        int width = BinaryPrimitives.ReadInt32LittleEndian(page.Dds.AsSpan(16));
        check(page.Tiles[1].Offset * width == new Vector2(20, 4) &&
              page.Tiles[1].Scale * width == new Vector2(8), "atlas UV transform");
        for (int row = 0; row < 4; ++row)
        for (int col = 0; col < 4; ++col)
        {
            int block = row * (width / 4) + col;
            byte expected = (byte)(1 + (1 - row % 2) * 2 + (1 - col % 2));
            check(!page.Dds.AsSpan(128 + block * 8, 8).ContainsAnyExcept(expected), "BC1 wrap gutter and corners");
        }
        int capacity = (width / 16) * (width / 16);
        for (int i = 2; i < capacity; i++) check(page.Add("tile", image) == Result.Added, "row rollover");
        check(page.Add("overflow", image) == Result.Full && page.Tiles.Count == capacity, "page boundary");

        var mixed = new PolLightmapAtlas();
        mixed.Add("square", image);
        image[12] = 4;
        mixed.Add("wide", image);
        image[12] = 8;
        mixed.Add("square2", image);
        check(mixed.Tiles[1].Offset * width == new Vector2(4, 20) &&
              mixed.Tiles[2].Offset * width == new Vector2(20, 4), "reuse rows by height");

        static PolTexture Section(string name, int index) => new()
        {
            Material = new GameBoxMaterial { TextureFileNames = [name, "wall.bmp"] },
            GameBoxTriangles = [0, 1, index]
        };
        var mesh = new PolMesh
        {
            VertexInfo = new PolVertexInfo
            {
                GameBoxPositions = new GameBoxVector3[4],
                Uvs = [[new(0, 0), new(1, 0), new(1, 1), new(2, 0)]]
            },
            Textures = [Section("^ok", 2), Section("^repeat", 2), Section("^repeat", 3), Section("other", 2)]
        };
        var model = new PolFile(100, [], [mesh], []);
        check(PolLightmapAtlas.Candidates(model).SetEquals(["^ok"]), "shared repeating UVs excluded");
    }
}
