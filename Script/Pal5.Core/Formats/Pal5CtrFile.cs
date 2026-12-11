namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Numerics;

    /// <summary>
    /// PAL5 <c>.ctr</c> grass layer. The block stores a depth-5 quadtree of
    /// grass texture layers; each leaf carries an 8x8 density grid over a
    /// 160-unit tile. Four neighbouring tiles share a 16x16 cell group
    /// (20-unit cells); the leaf's g range selects its quadrant in that group.
    /// </summary>
    public sealed class Pal5CtrFile
    {
        private const uint Magic = 0x0072_7463;
        private const byte Pad = 0xcd;

        public sealed class Leaf
        {
            public int Tex0 { get; init; } = -1;
            public int Tex1 { get; init; } = -1;
            public int[] G { get; init; } = new int[4];
            public byte[] Density { get; init; } = Array.Empty<byte>();
            public uint TileX { get; init; }
            public uint TileZ { get; init; }
        }

        public sealed class Grid
        {
            public byte[] Density { get; init; } = Array.Empty<byte>();
            /// <summary>Leaf Tex0: tall verge clumps (density 1).</summary>
            public short[] Texture { get; init; } = Array.Empty<short>();
            /// <summary>Leaf Tex1: fine transition-field grass (density 2).</summary>
            public short[] Texture1 { get; init; } = Array.Empty<short>();
        }

        private Grid? _grid;

        public int Depth { get; private set; }
        public List<Leaf> Leaves { get; } = new();

        public static Pal5CtrFile Read(byte[] raw)
        {
            if (raw.Length < 0x10 || BitConverter.ToUInt32(raw, 0) != Magic)
                throw new InvalidDataException("PAL5 .ctr bad magic");
            int zlib = FindZlib(raw);
            if (zlib < 0) throw new InvalidDataException("PAL5 .ctr has no zlib stream");
            byte[] body;
            using (var compressed = new MemoryStream(raw, zlib, raw.Length - zlib))
            using (var inflater = new ZLibStream(compressed, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                inflater.CopyTo(output);
                body = output.ToArray();
            }

            var file = new Pal5CtrFile();
            for (int depth = 1; depth <= 8; depth++)
            {
                var parser = new TreeParser(body, depth);
                parser.Node(0, 0, 0);
                if (parser.Ok && Align4(parser.Position) >= DataEnd(body))
                {
                    file.Depth = depth;
                    file.Leaves.AddRange(parser.Leaves);
                    return file;
                }
            }

            throw new InvalidDataException("PAL5 .ctr tree depth could not be determined");
        }

        /// <summary>
        /// Builds 256x256 block grids (20-unit cells) with the first grass
        /// texture and density byte per cell; empty cells have density 0.
        /// </summary>
        public Grid BuildGrid()
        {
            if (_grid != null) return _grid;
            var density = new byte[256 * 256];
            var texture = new short[256 * 256];
            var texture1 = new short[256 * 256];
            Array.Fill(texture, (short)-1);
            Array.Fill(texture1, (short)-1);
            foreach (Leaf leaf in Leaves)
            {
                if (leaf.Density.Length == 0 || leaf.Tex0 < 0) continue;
                int cols = leaf.G[2] - leaf.G[0] + 1;
                int rows = leaf.G[3] - leaf.G[1] + 1;
                if (cols <= 0 || rows <= 0) continue;
                int groupX = (int)(leaf.TileX >> 1) * 16;
                int groupZ = (int)(leaf.TileZ >> 1) * 16;
                for (int row = 0; row < rows; row++)
                {
                    int gz = groupZ + leaf.G[1] + row;
                    if ((uint)gz >= 256) continue;
                    for (int col = 0; col < cols; col++)
                    {
                        int gx = groupX + leaf.G[0] + col;
                        if ((uint)gx >= 256) continue;
                        int source = row * cols + col;
                        if (source >= leaf.Density.Length) continue;
                        int target = gz * 256 + gx;
                        density[target] = leaf.Density[source];
                        texture[target] = (short)leaf.Tex0;
                        texture1[target] = (short)leaf.Tex1;
                    }
                }
            }

            _grid = new Grid { Density = density, Texture = texture, Texture1 = texture1 };
            return _grid;
        }

        private static int FindZlib(byte[] raw)
        {
            for (int i = 0x10; i + 1 < raw.Length; i++)
                if (raw[i] == 0x78 && raw[i + 1] == 0x9c) return i;
            return -1;
        }

        private static int DataEnd(byte[] body)
        {
            for (int i = body.Length - 1; i >= 0; i--)
                if (body[i] != Pad) return i + 1;
            return 0;
        }

        private static int Align4(int value) => (value + 3) & ~3;

        private sealed class TreeParser
        {
            private readonly byte[] _body;
            private readonly int _depth;
            private int _position;
            public bool Ok = true;
            public List<Leaf> Leaves { get; } = new();
            public int Position => _position;

            public TreeParser(byte[] body, int depth)
            {
                _body = body;
                _depth = depth;
            }

            public void Node(int depth, uint tileX, uint tileZ)
            {
                if (Need(8) < 0) return;
                if (depth < _depth)
                {
                    for (uint child = 0; child < 4; child++)
                    {
                        Node(depth + 1, tileX * 2 + (child & 1), tileZ * 2 + ((child >> 1) & 1));
                        if (!Ok) return;
                    }

                    return;
                }

                Leaf(tileX, tileZ);
            }

            private void Leaf(uint tileX, uint tileZ)
            {
                int offset = Need(36);
                if (offset < 0) return;
                int tex0 = I32(offset);
                int tex1 = I32(offset + 4);
                int colorLength = I32(offset + 8);
                int[] g =
                [
                    I32(offset + 12), I32(offset + 16), I32(offset + 20), I32(offset + 24),
                ];
                int vertexCount = I32(offset + 28);
                int indexCount = I32(offset + 32);
                if (colorLength is < 0 or > 1 << 16 || vertexCount is < 0 or > 1 << 20 ||
                    indexCount is < 0 or > 1 << 20)
                {
                    Ok = false;
                    return;
                }

                byte[] density = Array.Empty<byte>();
                if (colorLength > 0)
                {
                    int densityOffset = Need(colorLength / 2);
                    if (densityOffset < 0) return;
                    density = new byte[colorLength / 2];
                    Array.Copy(_body, densityOffset, density, 0, density.Length);
                }

                if (vertexCount > 0 && Need(vertexCount * 12) < 0) return;
                if (indexCount > colorLength && Need((indexCount - colorLength) * 12) < 0) return;
                if (density.Length == 0) return;
                Leaves.Add(new Leaf
                {
                    Tex0 = tex0,
                    Tex1 = tex1,
                    G = g,
                    Density = density,
                    TileX = tileX,
                    TileZ = tileZ,
                });
            }

            private int Need(int count)
            {
                if (!Ok || _position + count > _body.Length)
                {
                    Ok = false;
                    return -1;
                }

                int offset = _position;
                _position += count;
                return offset;
            }

            private int I32(int offset) => BitConverter.ToInt32(_body, offset);
        }
    }
}
