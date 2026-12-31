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

            // One byte per 20-unit terrain quad, in a quadrant of a 16x16 patch.
            public int PatchColumn { get; init; }
            public int PatchRow { get; init; }
            public byte[] SurfaceCodes { get; init; } = [];
            public uint TileX { get; init; }
            public uint TileZ { get; init; }
        }

        private byte[]? _surfaceGrid;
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
            if (Pal.Compat.MathUtil.ContainsAnyExcept(body.AsSpan((int)reader.BaseStream.Position), 0xcd))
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

            int column = reader.ReadInt32(), row = reader.ReadInt32();
            int terrain = reader.ReadInt32();
            int x0 = reader.ReadInt32(), z0 = reader.ReadInt32();
            int x1 = reader.ReadInt32(), z1 = reader.ReadInt32();
            int vertices = reader.ReadInt32(), total = reader.ReadInt32();
            // Up to 8x8 terrain quads, two triangles per byte, then explicit
            // vertices and 12-byte face records indexed within this leaf.
            if (terrain is not (0 or 128) || vertices < 0 || total < terrain ||
                (vertices + (long)total - terrain) * 12 + terrain / 2 > reader.BaseStream.Length - reader.BaseStream.Position)
                throw new InvalidDataException("Invalid PAL5 .ctr leaf size");
            if (terrain == 0 && total == 0 && vertices == 0) return;
            if (terrain != 0 && (column != x / 2 || row != z / 2 ||
                x0 != 8 * (x % 2) || z0 != 8 * (z % 2) || x1 != x0 + 7 || z1 != z0 + 7))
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
                PatchColumn = column, PatchRow = row, SurfaceCodes = grid,
            });
        }

        /// <summary>Block-local surface codes. Zero indicates an empty cell.</summary>
        public ReadOnlySpan<byte> SurfaceGrid()
        {
            if (_surfaceGrid != null) return _surfaceGrid;
            var grid = new byte[256 * 256];
            foreach (Leaf leaf in Leaves)
            {
                if (leaf.SurfaceCodes.Length == 0) continue;
                int offset = (int)(leaf.TileZ * 8 * 256 + leaf.TileX * 8);
                for (int row = 0; row < 8; row++)
                    leaf.SurfaceCodes.AsSpan(8 * row, 8).CopyTo(grid.AsSpan(offset + 256 * row));
            }
            return _surfaceGrid = grid;
        }
    }
}
