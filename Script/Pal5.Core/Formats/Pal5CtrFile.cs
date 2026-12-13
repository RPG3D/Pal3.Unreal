namespace Pal5.Core.Formats
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Numerics;
    using Pal.SceneRuntime;

    /// <summary>
    /// Steam v8 collision quadtree. Each leaf has an optional terrain grid
    /// and a separate indexed triangle list. Surface codes are kept opaque.
    /// </summary>
    public sealed class Pal5CtrFile
    {
        private const uint Magic = 0x0072_7463;
        private const int MaxBodyBytes = 32 * 1024 * 1024;
        public const int TreeDepth = 5;

        public readonly record struct Triangle(ushort A, ushort B, ushort C, ushort Kind, ushort Tag);

        public sealed class Leaf
        {
            public float MinY { get; init; }
            public float MaxY { get; init; }
            public Vector3[] Vertices { get; init; } = [];
            public Triangle[] Triangles { get; init; } = [];

            // Legacy names used only by the optional CTR visualization.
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
            public short[] Texture { get; init; } = Array.Empty<short>();
            public short[] Texture1 { get; init; } = Array.Empty<short>();
        }

        private Grid? _grid;

        public int Depth => TreeDepth;
        public List<Leaf> Leaves { get; } = new();

        // Large triangles may be listed in many leaves. Their actual world
        // vertices, not the leaf's nominal extent, determine the query bounds.
        public IEnumerable<Triangle3> ExplicitFaces()
        {
            foreach (Leaf leaf in Leaves)
            foreach (Triangle face in leaf.Triangles)
            {
                var v = leaf.Vertices;
                yield return new Triangle3(v[face.A], v[face.B], v[face.C], face.Kind | ((uint)face.Tag << 16));
            }
        }

        public static Pal5CtrFile Read(byte[] raw)
        {
            if (raw.Length < 0x10 || BitConverter.ToUInt32(raw, 0) != Magic)
                throw new InvalidDataException("PAL5 .ctr bad magic");
            if (BitConverter.ToUInt32(raw, 4) != 8) throw new InvalidDataException("Unsupported PAL5 .ctr version");
            int compressed = BitConverter.ToInt32(raw, 8);
            int length = BitConverter.ToInt32(raw, 12);
            if (compressed != raw.Length - 16 || length is <= 0 or > MaxBodyBytes)
                throw new InvalidDataException("Invalid PAL5 .ctr size");
            var body = new byte[length];
            using var inflater = new ZLibStream(new MemoryStream(raw, 16, compressed), CompressionMode.Decompress);
            inflater.ReadExactly(body);
            if (inflater.ReadByte() >= 0) throw new InvalidDataException("Excess PAL5 .ctr data");

            var file = new Pal5CtrFile();
            using var reader = new BinaryReader(new MemoryStream(body, writable: false));
            file.ReadNode(reader, 0, 0, 0);
            // The decompressed buffer includes a large unused allocation.
            if (body.AsSpan((int)reader.BaseStream.Position).ContainsAnyExcept((byte)0xcd))
                throw new InvalidDataException("Unexpected PAL5 .ctr trailing data");
            return file;
        }

        private void ReadNode(BinaryReader reader, int depth, uint x, uint z)
        {
            float min = reader.ReadSingle(), max = reader.ReadSingle();
            if (depth < TreeDepth)
            {
                for (uint child = 0; child < 4; child++)
                    ReadNode(reader, depth + 1, x * 2 + (child & 1), z * 2 + (child >> 1));
                return;
            }

            int a = reader.ReadInt32(), b = reader.ReadInt32();
            int terrain = reader.ReadInt32();
            int[] range = [reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32()];
            int vertices = reader.ReadInt32(), total = reader.ReadInt32();
            // Up to 8x8 terrain quads, two triangles per byte, then explicit
            // vertices and 12-byte face records indexed within this leaf.
            if (terrain is not (0 or 128) || vertices < 0 || total < terrain ||
                (vertices + (long)total - terrain) * 12 + terrain / 2 > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid PAL5 .ctr leaf size");
            if (terrain == 0 && total == 0 && vertices == 0) return;
            if (terrain != 0 && (range[0] is < 0 or > 8 || range[1] is < 0 or > 8 ||
                                 range[2] != range[0] + 7 || range[3] != range[1] + 7))
                throw new InvalidDataException("Invalid PAL5 .ctr terrain range");
            var grid = reader.ReadBytes(terrain / 2);
            var points = new Vector3[vertices];
            for (int i = 0; i < points.Length; i++)
            {
                var point = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                    throw new InvalidDataException("Invalid PAL5 .ctr vertex");
                points[i] = point;
            }

            var faces = new Triangle[total - terrain];
            for (int i = 0; i < faces.Length; i++)
            {
                ushort v0 = reader.ReadUInt16(), v1 = reader.ReadUInt16(), v2 = reader.ReadUInt16();
                reader.ReadUInt16(); // 0xcdcd alignment
                if (v0 >= vertices || v1 >= vertices || v2 >= vertices)
                    throw new InvalidDataException("Invalid PAL5 .ctr triangle index");
                faces[i] = new(v0, v1, v2, reader.ReadUInt16(), reader.ReadUInt16());
            }
            Leaves.Add(new Leaf
            {
                TileX = x, TileZ = z, MinY = min, MaxY = max, Vertices = points, Triangles = faces,
                Tex0 = a, Tex1 = b, G = range, Density = grid,
            });
        }

        /// <summary>Legacy diagnostic overlay. Does not determine walkability.</summary>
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
    }
}
