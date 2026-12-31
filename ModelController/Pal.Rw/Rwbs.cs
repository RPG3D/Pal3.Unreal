namespace Pal4.Core.Formats
{
    using System;
    using System.Buffers.Binary;
    using System.Collections.Generic;
    using System.IO;

    /// <summary>RenderWare binary stream chunk (12-byte header).</summary>
    public sealed class RwbsChunk
    {
        public uint Type { get; init; }
        public int Offset { get; init; }
        public int PayloadLength { get; init; }
        public ushort Build { get; init; }
        public ushort Version { get; init; }

        public int PayloadOffset => Offset + RwbsReader.HeaderSize;
        public int EndOffset => PayloadOffset + PayloadLength;

        public string Name => RwbsChunkTypes.Name(Type);

        public override string ToString() =>
            $"@0x{Offset:x} 0x{Type:x8} {Name} payload={PayloadLength} v{Version}.{Build}";
    }

    public static class RwbsChunkTypes
    {
        public static string Name(uint type) => type switch
        {
            0x1 => "STRUCT",
            0x2 => "STRING",
            0x3 => "EXTENSION",
            0x6 => "TEXTURE",
            0x7 => "MATERIAL",
            0x8 => "MATERIAL_LIST",
            0x9 => "ATOMIC_SECTOR",
            0xA => "PLANE_SECTOR",
            0xB => "WORLD",
            0xE => "FRAME_LIST",
            0xF => "GEOMETRY",
            0x10 => "CLUMP",
            0x14 => "ATOMIC",
            0x1A => "GEOMETRY_LIST",
            0x1B => "ANIM_ANIMATION",
            0x1F => "RIGHT_TO_RENDER",
            0x29 => "CHUNK_GROUP_START",
            0x2A => "CHUNK_GROUP_END",
            0x2B => "UVANIMDICT",
            0x50E => "PLUGIN_BINMESH",
            0x105 => "PLUGIN_MORPH",
            0x116 => "PLUGIN_SKIN",
            0x11E => "PLUGIN_HANIM",
            0x11F => "PLUGIN_USERDATA",
            0x120 => "PLUGIN_LIGHTMAP",
            0x253F2FE => "PLUGIN_NODENAME",
            _ => "?",
        };
    }

    /// <summary>
    /// Reads RWBS headers and bounds children by their containing payload.
    /// </summary>
    public static class RwbsReader
    {
        public const int HeaderSize = 12;

        public static int GetTexCoordSetCount(uint flags)
        {
            int count = (int)((flags >> 16) & 0xff);
            return count != 0 ? count : (flags & 0x80) != 0 ? 2 : (flags & 4) != 0 ? 1 : 0;
        }

        public static RwbsChunk ReadChunk(byte[] data, int offset) => ReadChunk(data, offset, data.Length);

        public static RwbsChunk ReadChunk(byte[] data, int offset, int end)
        {
            if (offset < 0 || end < offset || end > data.Length || end - offset < HeaderSize)
            {
                throw new InvalidDataException($"RWBS header at 0x{offset:x} exceeds parent ending at 0x{end:x}");
            }

            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4, 4));
            ushort build = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 8, 2));
            ushort version = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset + 10, 2));
            if (length > end - offset - HeaderSize)
            {
                throw new InvalidDataException(
                    $"RWBS chunk at 0x{offset:x} has payload {length} beyond parent ending at 0x{end:x}");
            }

            return new RwbsChunk
            {
                Type = type,
                Offset = offset,
                PayloadLength = (int)length,
                Build = build,
                Version = version,
            };
        }

        public static List<RwbsChunk> ReadChildren(byte[] data, RwbsChunk parent) =>
            ReadChildren(data, parent.PayloadOffset, parent.EndOffset);

        public static List<RwbsChunk> ReadChildren(byte[] data, int start, int end)
        {
            List<RwbsChunk> chunks = new List<RwbsChunk>();
            int offset = start;
            while (offset < end)
            {
                RwbsChunk chunk = ReadChunk(data, offset, end);
                chunks.Add(chunk);
                offset = chunk.EndOffset;
            }

            return chunks;
        }

        public static RwbsChunk RequireChunk(byte[] data, int offset, int end, uint type)
        {
            RwbsChunk chunk = ReadChunk(data, offset, end);
            if (chunk.Type != type)
            {
                throw new InvalidDataException($"Expected {RwbsChunkTypes.Name(type)} at 0x{offset:x}, got {chunk}");
            }

            return chunk;
        }
    }

    public ref struct RwbsPayloadReader
    {
        private readonly byte[] _data;
        private readonly RwbsChunk _chunk;
        private int _offset;

        public RwbsPayloadReader(byte[] data, RwbsChunk chunk)
        {
            _data = data;
            _chunk = chunk;
            _offset = chunk.PayloadOffset;
        }

        public int Remaining => _chunk.EndOffset - _offset;

        public ReadOnlySpan<byte> ReadBytes(int length)
        {
            if (length < 0 || length > Remaining)
            {
                throw new InvalidDataException($"Read of {length} bytes at 0x{_offset:x} exceeds {_chunk}");
            }

            ReadOnlySpan<byte> bytes = _data.AsSpan(_offset, length);
            _offset += length;
            return bytes;
        }

        public ushort ReadU16() => BinaryPrimitives.ReadUInt16LittleEndian(ReadBytes(2));
        public uint ReadU32() => BinaryPrimitives.ReadUInt32LittleEndian(ReadBytes(4));
        public int ReadI32() => BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(4));
        public float ReadF32() => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32LittleEndian(ReadBytes(4)));
        public Vec3f ReadVec3() => new(ReadF32(), ReadF32(), ReadF32());

        public void RequireCount(uint count, int itemBytes)
        {
            if (count > Remaining / itemBytes)
            {
                throw new InvalidDataException($"Count {count} with {itemBytes}-byte records exceeds {_chunk}");
            }
        }

        public void RequireEnd()
        {
            if (Remaining != 0)
            {
                throw new InvalidDataException($"{Remaining} unconsumed payload bytes in {_chunk}");
            }
        }
    }
}
