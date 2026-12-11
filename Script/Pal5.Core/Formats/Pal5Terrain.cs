namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.IO.Compression;
    using System.Numerics;
    using Pal3.Core.DataReader.Cpk.Lzo;

    public readonly record struct Pal5GrassPlacement(int Vertex, int Frame);

    /// <summary>One 320x320 terrain patch (17x17 shared-edge vertex grid).</summary>
    public sealed class Pal5TerrainPatch
    {
        public float MinX { get; init; }
        public float MinZ { get; init; }
        public int BlockColumn { get; init; }
        public int BlockRow { get; init; }
        public float[] Heights { get; } = new float[Pal5TerrainFile.PatchVertices];
        public Vector3[] Normals { get; } = new Vector3[Pal5TerrainFile.PatchVertices];
        public int[] TextureTable { get; } = [-1, -1, -1, -1];
        /// <summary>Authored terrain prelight in D3DCOLOR (ARGB8), row-major.</summary>
        public uint[] BakedColors { get; } = new uint[Pal5TerrainFile.PatchVertices];
        public Pal5GrassPlacement[] Grass { get; internal set; } = [];
        public int GrassTextureId { get; internal set; } = -1;

        public float HeightAt(float x, float z)
        {
            float fx = Math.Clamp((x - MinX) / Pal5TerrainFile.CellWorldSize, 0f, 16f);
            float fz = Math.Clamp((z - MinZ) / Pal5TerrainFile.CellWorldSize, 0f, 16f);
            int ix = (int)MathF.Floor(fx);
            int iz = (int)MathF.Floor(fz);
            int x1 = Math.Min(ix + 1, 16);
            int z1 = Math.Min(iz + 1, 16);
            float tx = fx - ix;
            float tz = fz - iz;
            float top = Heights[iz * 17 + ix] * (1 - tx) + Heights[iz * 17 + x1] * tx;
            float bottom = Heights[z1 * 17 + ix] * (1 - tx) + Heights[z1 * 17 + x1] * tx;
            return top * (1 - tz) + bottom * tz;
        }

        public Vector3 NormalAt(float x, float z)
        {
            float fx = Math.Clamp((x - MinX) / Pal5TerrainFile.CellWorldSize, 0f, 16f);
            float fz = Math.Clamp((z - MinZ) / Pal5TerrainFile.CellWorldSize, 0f, 16f);
            int ix = (int)MathF.Floor(fx);
            int iz = (int)MathF.Floor(fz);
            int x1 = Math.Min(ix + 1, 16);
            int z1 = Math.Min(iz + 1, 16);
            float tx = fx - ix;
            float tz = fz - iz;
            Vector3 top = Vector3.Lerp(Normals[iz * 17 + ix], Normals[iz * 17 + x1], tx);
            Vector3 bottom = Vector3.Lerp(Normals[z1 * 17 + ix], Normals[z1 * 17 + x1], tx);
            Vector3 n = Vector3.Lerp(top, bottom, tz);
            return n.LengthSquared() > 1e-8f ? Vector3.Normalize(n) : new Vector3(0f, 1f, 0f);
        }
    }

    /// <summary>
    /// PAL5 <c>.mp</c> terrain: GameBox container (magic 0x0001e240) with a
    /// zlib body of row-major, variable-length patch records in the Steam
    /// version-20 maps.
    /// </summary>
    public sealed class Pal5TerrainFile
    {
        public const int PatchEdge = 17;
        public const int PatchVertices = PatchEdge * PatchEdge;
        public const float PatchWorldSize = 320f;
        public const float CellWorldSize = PatchWorldSize / 16f;

        private const int SteamVersion = 20;
        private const int PatchGridEdgeOffset = 28;
        private const int LayerRepeatOffset = 52;
        private const int CompressedLengthOffset = 56;
        private const int CompressedDataOffset = 60;
        private const int HeightOffset = 8;
        private const int NormalOffset = HeightOffset + PatchVertices;
        private const int ColorOffset = NormalOffset + PatchVertices * 3;
        private const int PaletteOffset = ColorOffset + PatchVertices;
        private const int CountOffset = PaletteOffset + 4;
        private const int PairsOffset = CountOffset + 1;
        private const uint GameBoxMagic = 0x0001e240;

        public List<Pal5TerrainPatch> Patches { get; } = new();
        public int[] TextureIds { get; private set; } = [-1, -1, -1, -1];
        public float LayerRepeat { get; private init; } = 1f;

        public static Pal5TerrainFile Read(byte[] raw)
        {
            if (raw.Length < CompressedDataOffset) throw new InvalidDataException("PAL5 .mp too small");
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(raw);
            if (magic != GameBoxMagic) throw new InvalidDataException($"PAL5 .mp bad magic 0x{magic:x8}");
            int version = IntAt(raw, 1);
            if (version != SteamVersion)
                throw new InvalidDataException($"Unsupported PAL5 .mp version {version}");

            int gridEdge = IntAt(raw, PatchGridEdgeOffset / 4);
            if (gridEdge != 16) throw new InvalidDataException($"Unsupported PAL5 .mp patch grid {gridEdge}");
            int compressedLength = IntAt(raw, CompressedLengthOffset / 4);
            if (compressedLength <= 0 || compressedLength > raw.Length - CompressedDataOffset)
                throw new InvalidDataException("PAL5 .mp invalid compressed length");
            byte[] body;
            using (var compressed = new MemoryStream(raw, CompressedDataOffset, compressedLength))
            using (var inflater = new ZLibStream(compressed, CompressionMode.Decompress))
            using (var output = new MemoryStream())
            {
                inflater.CopyTo(output);
                body = output.ToArray();
            }

            float layerRepeat = FloatAt(raw, LayerRepeatOffset / 4);
            var file = new Pal5TerrainFile
            {
                LayerRepeat = float.IsFinite(layerRepeat) && layerRepeat > 0f ? layerRepeat : 1f,
            };
            file.ParsePatches(body, gridEdge);
            return file;
        }

        public float? HeightAt(float x, float z)
        {
            foreach (Pal5TerrainPatch patch in Patches)
            {
                if (x >= patch.MinX && x <= patch.MinX + PatchWorldSize &&
                    z >= patch.MinZ && z <= patch.MinZ + PatchWorldSize)
                {
                    return patch.HeightAt(x, z);
                }
            }

            return null;
        }

        public Vector3? NormalAt(float x, float z)
        {
            foreach (Pal5TerrainPatch patch in Patches)
            {
                if (x >= patch.MinX && x <= patch.MinX + PatchWorldSize &&
                    z >= patch.MinZ && z <= patch.MinZ + PatchWorldSize)
                {
                    return patch.NormalAt(x, z);
                }
            }

            return null;
        }

        private void ParsePatches(byte[] body, int gridEdge)
        {
            int words = body.Length / 4;
            int offset = 0;
            for (int p = 0; p < gridEdge * gridEdge; p++)
            {
                if (offset + PairsOffset > words)
                    throw new InvalidDataException($"PAL5 .mp truncated at patch {p}");
                int count = IntAt(body, offset + CountOffset);
                int recordWords = PairsOffset + count * 2 + (count > 0 ? 1 : 0);
                if (count is < 0 or > PatchVertices || offset + recordWords > words)
                    throw new InvalidDataException($"PAL5 .mp invalid tail at patch {p}");

                var patch = new Pal5TerrainPatch
                {
                    MinX = FloatAt(body, offset + 3),
                    MinZ = FloatAt(body, offset + 5),
                    BlockColumn = p % gridEdge,
                    BlockRow = p / gridEdge,
                };

                for (int v = 0; v < PatchVertices; v++)
                {
                    patch.Heights[v] = FloatAt(body, offset + HeightOffset + v);
                    int b = offset + NormalOffset + v * 3;
                    patch.Normals[v] = new Vector3(FloatAt(body, b), FloatAt(body, b + 1), FloatAt(body, b + 2));
                    // Stored as an IEEE float representing the signed ARGB8 integer.
                    // -1 is opaque white. Convert numerically before reading channels.
                    float encoded = FloatAt(body, offset + ColorOffset + v);
                    patch.BakedColors[v] = encoded is >= -16_777_216f and <= -1f
                        ? unchecked((uint)(int)encoded)
                        : uint.MaxValue;
                }

                for (int slot = 0; slot < 4; slot++)
                    patch.TextureTable[slot] = IntAt(body, offset + PaletteOffset + slot);
                ParsePatchTail(body, offset + PairsOffset, count, patch);
                Patches.Add(patch);
                offset += recordWords;
            }
            if (offset * 4 != body.Length) throw new InvalidDataException("PAL5 .mp unexpected trailing data");
            TextureIds = Patches[^1].TextureTable;
        }

        private static void ParsePatchTail(byte[] body, int offset, int count, Pal5TerrainPatch patch)
        {
            if (count == 0) return;
            var placements = new Pal5GrassPlacement[count];
            for (int k = 0; k < count; k++)
            {
                int vertex = IntAt(body, offset + 2 * k);
                int frame = IntAt(body, offset + 2 * k + 1);
                if (vertex is < 0 or >= PatchVertices || frame < 0)
                    throw new InvalidDataException("PAL5 .mp invalid grass placement");
                placements[k] = new Pal5GrassPlacement(vertex, frame);
            }

            patch.Grass = placements;
            patch.GrassTextureId = IntAt(body, offset + 2 * count);
        }

        private static float FloatAt(byte[] data, int word) =>
            BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(word * 4));

        private static int IntAt(byte[] data, int word) =>
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(word * 4));
    }

    /// <summary>One 64x64 four-channel blend-weight raster for a terrain patch.</summary>
    public sealed class Pal5AlpPatch
    {
        public int LayerCount { get; init; }
        public byte[][] Planes { get; init; } = [];
    }

    /// <summary>
    /// PAL5 <c>alphamap_R_C.alp</c>: 256-entry patch table followed by
    /// LZO1X-compressed 64x64 weight rasters (the table has a known
    /// corruption in entries 2-3; ranges are recovered from contiguity).
    /// </summary>
    public sealed class Pal5AlpFile
    {
        private const int TableEntries = 256;
        private const int TableBytes = TableEntries * 8;
        private const int WeightEdge = 64;
        private const int WeightTexels = WeightEdge * WeightEdge;
        private const int DecompressedLength = (WeightTexels + 0x40c) * 4;

        public List<Pal5AlpPatch> Patches { get; } = new();

        public static Pal5AlpFile Read(byte[] raw)
        {
            var file = new Pal5AlpFile();
            if (raw.Length < TableBytes) return file;

            (int offset, int length)[] ranges = RecoverRanges(raw);
            foreach ((int offset, int length) in ranges)
            {
                file.Patches.Add(DecodePatch(raw, offset, length));
            }

            return file;
        }

        public Pal5AlpPatch? Patch(int column, int row) =>
            column is >= 0 and < 16 && row is >= 0 and < 16 && row * 16 + column < Patches.Count
                ? Patches[row * 16 + column]
                : null;

        private static (int, int)[] RecoverRanges(byte[] raw)
        {
            int length = raw.Length;
            var offsets = new int[TableEntries];
            Array.Fill(offsets, -1);
            for (int p = 0; p < TableEntries; p++)
            {
                int offset = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p * 8));
                if (offset >= TableBytes && offset < length) offsets[p] = offset;
            }

            for (int p = 0; p < TableEntries; p++)
            {
                if (offsets[p] >= 0) continue;
                int previous = p == 0 ? TableBytes : offsets[p - 1];
                int previousLength = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(Math.Max(0, p - 1) * 8 + 4)) & 0xffff;
                offsets[p] = Math.Min(length, previous + previousLength);
            }

            var ranges = new (int, int)[TableEntries];
            for (int p = 0; p < TableEntries; p++)
            {
                int start = offsets[p];
                int end = p + 1 < TableEntries ? Math.Min(offsets[p + 1], length) : length;
                ranges[p] = (start, Math.Max(0, end - start));
            }

            return ranges;
        }

        private static Pal5AlpPatch DecodePatch(byte[] raw, int offset, int length)
        {
            var empty = new Pal5AlpPatch();
            if (length <= 0 || offset < TableBytes || offset + length > raw.Length) return empty;

            byte[] decompressed = new byte[DecompressedLength];
            try
            {
                MiniLzo.Decompress(raw.AsSpan(offset, length), decompressed);
            }
            catch
            {
                return empty;
            }

            if (decompressed.Length < 12 + WeightTexels * 4 ||
                BinaryPrimitives.ReadInt32LittleEndian(decompressed) != WeightEdge ||
                BinaryPrimitives.ReadInt32LittleEndian(decompressed.AsSpan(4)) != WeightEdge)
            {
                return empty;
            }

            int encoded = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(decompressed.AsSpan(8)), 0, 3);
            var planes = new byte[4][];
            for (int slot = 0; slot < 4; slot++)
            {
                var plane = new byte[WeightTexels];
                for (int i = 0; i < WeightTexels; i++) plane[i] = decompressed[12 + i * 4 + slot];
                planes[slot] = plane;
            }

            return new Pal5AlpPatch { LayerCount = encoded + 1, Planes = planes };
        }
    }
}
