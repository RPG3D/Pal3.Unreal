namespace Pal5.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;
    using System.Numerics;

    /// <summary>One placed scene object from a PAL5 <c>.nod</c> block.</summary>
    public sealed class Pal5Node
    {
        public string Name { get; init; } = string.Empty;
        public Vector3 Position { get; init; }
        public Vector3 Scale { get; init; } = Vector3.One;
        public Vector3 RotationDegrees { get; init; }
        public uint Id { get; init; }
        public uint AssetId { get; init; }
    }

    /// <summary>
    /// PAL5 <c>Map/&lt;map&gt;/&lt;map&gt;_r_c.nod</c> object list. Each block's
    /// patch/object coordinates are absolute world space, so blocks merge by
    /// concatenation. Layout: GameBox magic, version, nodeCount, nodes of
    /// 100-byte name + 3x vec3 + 3 floats + id + assetId + flags + AABB + 7 u32.
    /// </summary>
    public sealed class Pal5NodFile
    {
        private const uint GameBoxMagic = 0x0001e240;
        private const int NodeSize = 100 + 3 * 12 + 3 * 4 + 4 + 4 + 4 + 24 + 28;

        public List<Pal5Node> Nodes { get; } = new();

        public static Pal5NodFile Read(byte[] raw)
        {
            if (raw.Length < 16) throw new InvalidDataException("PAL5 .nod too small");
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(raw);
            if (magic != GameBoxMagic) throw new InvalidDataException($"PAL5 .nod bad magic 0x{magic:x8}");

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(4));
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(8));
            var file = new Pal5NodFile();
            int offset = 12;
            for (uint i = 0; i < count && offset + NodeSize <= raw.Length; i++)
            {
                string name = Pal5Gbk.ReadFixedString(raw, offset, 100);
                offset += 100;
                Vector3 position = ReadVector3(raw, ref offset);
                Vector3 scale = ReadVector3(raw, ref offset);
                Vector3 rotation = ReadVector3(raw, ref offset);
                offset += 12; // three unused floats
                uint id = ReadU32(raw, ref offset);
                uint assetId = ReadU32(raw, ref offset);
                offset += 4; // flags
                offset += 24; // AABB
                offset += 28; // reserved
                file.Nodes.Add(new Pal5Node
                {
                    Name = name,
                    Position = position,
                    Scale = scale,
                    RotationDegrees = rotation,
                    Id = id,
                    AssetId = assetId,
                });
            }

            return file;
        }

        private static Vector3 ReadVector3(byte[] data, ref int offset)
        {
            var value = new Vector3(
                Pal.Compat.MathUtil.ReadSingleLittleEndian(data.AsSpan(offset)),
                Pal.Compat.MathUtil.ReadSingleLittleEndian(data.AsSpan(offset + 4)),
                Pal.Compat.MathUtil.ReadSingleLittleEndian(data.AsSpan(offset + 8)));
            offset += 12;
            return value;
        }

        private static uint ReadU32(byte[] data, ref int offset)
        {
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
            offset += 4;
            return value;
        }
    }
}
